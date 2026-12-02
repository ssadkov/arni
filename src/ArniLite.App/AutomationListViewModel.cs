using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using ArniLite.Api;
using ArniLite.Core;
using ArniLite.Storage;
using ArniLite.Windows;

namespace ArniLite
{
    public sealed class AutomationListViewModel : ViewModelBase
    {
        private const int RunTimeoutMinutes = 30;
        private readonly ChatSession _chat;
        private readonly Func<bool> _signedIn;
        private ITelegramDelivery _telegram;
        private readonly bool _scoped;
        private readonly string _directory;
        private AutomationCatalog _catalog;
        private string _accountId = string.Empty;
        private readonly DispatcherTimer _timer;
        private CancellationTokenSource _run = new CancellationTokenSource();
        private bool _open;
        private bool _running;
        private bool _catchUpDone;
        private string _name = string.Empty;
        private string _prompt = string.Empty;
        private string _folder = string.Empty;
        private string _hour = "9";
        private string _minute = "0";
        private string _status = string.Empty;
        private AutomationChoice _interval;
        private AutomationChoice _delivery;
        private AutomationChoice _day;
        private string _bindingStatus = "none";
        private string _bindingName = string.Empty;
        private string _linkId = string.Empty;
        private string _bindingId = string.Empty;
        private int _bindWatch;
        private CatalogModel _model;
        private string _editingId = string.Empty;
        private string _editingZone = string.Empty;
        private string _historyId = string.Empty;

        public AutomationListViewModel(ChatSession chat, Func<bool> signedIn, AutomationCatalog catalog = null, ITelegramDelivery telegram = null)
            : this(chat, signedIn, catalog, (string)null)
        {
            _telegram = telegram;
        }

        public AutomationListViewModel(ChatSession chat, Func<bool> signedIn, string dataDirectory)
            : this(chat, signedIn, null, dataDirectory ?? throw new ArgumentNullException(nameof(dataDirectory)))
        {
        }

        private AutomationListViewModel(ChatSession chat, Func<bool> signedIn, AutomationCatalog catalog, string dataDirectory)
        {
            _chat = chat ?? throw new ArgumentNullException(nameof(chat));
            _signedIn = signedIn ?? (() => false);
            _scoped = catalog == null;
            _directory = dataDirectory ?? AppPaths.DataDirectory;
            _catalog = catalog ?? AutomationCatalog.Empty();
            Intervals = new ObservableCollection<AutomationChoice>();
            Deliveries = new ObservableCollection<AutomationChoice>();
            Days = new ObservableCollection<AutomationChoice>();
            Rows = new ObservableCollection<AutomationRow>();
            History = new ObservableCollection<string>();
            CreateCommand = new RelayCommand(Create);
            PickFolderCommand = new RelayCommand(PickFolder);
            CloseCommand = new RelayCommand(() => IsOpen = false);
            OpenCommand = new RelayCommand(Open);
            CancelEditCommand = new RelayCommand(CancelEdit);
            CloseHistoryCommand = new RelayCommand(CloseHistory);
            LinkCommand = new RelayCommand(async () => await LinkAsync());
            ConfirmCommand = new RelayCommand(async () => await ConfirmAsync());
            UnlinkCommand = new RelayCommand(async () => await UnlinkAsync());
            StringCatalog.LanguageChanged += (_, _) => RefreshLabels();
            RefreshLabels();
            Reload();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            _timer.Tick += (_, _) => { Notify(nameof(ScheduleCaption)); _ = TickAsync(); };
            _timer.Start();
            if (!_scoped && _signedIn())
            {
                _ = DispatchAsync(true);
            }
        }

        public void UseAccount(string accountId)
        {
            if (!_scoped)
            {
                return;
            }

            var id = (accountId ?? string.Empty).Trim();
            if (string.Equals(id, _accountId, StringComparison.Ordinal))
            {
                if (id.Length > 0 && _signedIn() && !_catchUpDone)
                {
                    _ = DispatchAsync(true);
                }

                return;
            }

            try { _run.Cancel(); }
            catch (ObjectDisposedException) { }
            CloseHistory();
            CancelEdit();
            _catchUpDone = false;
            try
            {
                _catalog = id.Length == 0 ? AutomationCatalog.Empty() : AutomationCatalog.ForAccount(_directory, id);
                _accountId = id;
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                _catalog = AutomationCatalog.Empty();
                _accountId = string.Empty;
                Status = ex.Message;
            }

            _bindWatch++;
            _bindingStatus = "none";
            _bindingName = string.Empty;
            _linkId = string.Empty;
            _bindingId = string.Empty;
            Notify(nameof(ShowTelegramLink));
            Notify(nameof(ShowTelegramConfirm));
            Notify(nameof(ShowTelegramUnlink));
            Notify(nameof(DeliveryCaption));
            Notify(nameof(TelegramCaption));
            Reload();
            if (ShowTelegram && _accountId.Length > 0)
            {
                _ = LoadBindingAsync();
            }
            if (_accountId.Length > 0 && _signedIn())
            {
                _ = DispatchAsync(true);
            }
        }

        public ObservableCollection<AutomationChoice> Intervals { get; }
        public ObservableCollection<AutomationChoice> Deliveries { get; }
        public ObservableCollection<AutomationChoice> Days { get; }
        public ObservableCollection<AutomationRow> Rows { get; }
        public ObservableCollection<string> History { get; }
        public ICommand CreateCommand { get; }
        public ICommand PickFolderCommand { get; }
        public ICommand CloseCommand { get; }
        public ICommand OpenCommand { get; }
        public ICommand CancelEditCommand { get; }
        public ICommand CloseHistoryCommand { get; }
        public ICommand LinkCommand { get; }
        public ICommand ConfirmCommand { get; }
        public ICommand UnlinkCommand { get; }
        public bool IsEditing => _editingId.Length > 0;
        public string SubmitLabel => StringCatalog.Get(IsEditing ? "AutomationSave" : "AutomationCreate");
        public bool HistoryOpen => _historyId.Length > 0;
        public bool HistoryEmpty => HistoryOpen && History.Count == 0;
        public string HistoryTitle
        {
            get
            {
                foreach (var item in _catalog.Items)
                {
                    if (item.Id == _historyId)
                    {
                        return item.Name + " · " + StringCatalog.Get("AutomationHistory");
                    }
                }

                return StringCatalog.Get("AutomationHistory");
            }
        }

        public bool IsOpen
        {
            get => _open;
            set { _open = value; Notify(nameof(IsOpen)); }
        }

        public string Name
        {
            get => _name;
            set { _name = value ?? string.Empty; Notify(nameof(Name)); }
        }

        public string Prompt
        {
            get => _prompt;
            set { _prompt = value ?? string.Empty; Notify(nameof(Prompt)); }
        }

        public string Folder
        {
            get => _folder;
            set { _folder = value ?? string.Empty; Notify(nameof(Folder)); Notify(nameof(DeliveryCaption)); }
        }

        public string Hour
        {
            get => _hour;
            set { _hour = value ?? string.Empty; Notify(nameof(Hour)); Notify(nameof(ScheduleCaption)); }
        }

        public string Minute
        {
            get => _minute;
            set { _minute = value ?? string.Empty; Notify(nameof(Minute)); Notify(nameof(ScheduleCaption)); }
        }

        public string Status
        {
            get => _status;
            private set { _status = value ?? string.Empty; Notify(nameof(Status)); }
        }

        public AutomationChoice SelectedDelivery
        {
            get => _delivery;
            set
            {
                _delivery = value;
                Notify(nameof(SelectedDelivery));
                Notify(nameof(ShowTelegram));
                Notify(nameof(ShowTelegramLink));
                Notify(nameof(ShowTelegramConfirm));
                Notify(nameof(ShowTelegramUnlink));
                Notify(nameof(DeliveryCaption));
                Notify(nameof(TelegramCaption));
                if (value != null && value.Id == "telegram")
                {
                    _ = LoadBindingAsync();
                }
            }
        }

        public string DeliveryCaption
        {
            get
            {
                if (!ShowTelegram)
                {
                    return StringCatalog.Get("AutomationDeliveryLocal");
                }

                var target = _bindingStatus == "active" && _bindingName.Length > 0
                    ? StringCatalog.Get("AutomationDeliveryTarget", _bindingName)
                    : StringCatalog.Get("AutomationTelegramNone");
                return string.IsNullOrWhiteSpace(Folder) ? target : target + " " + StringCatalog.Get("AutomationDeliveryFolder");
            }
        }

        public string TelegramCaption
        {
            get
            {
                if (_bindingStatus == "matched")
                {
                    return StringCatalog.Get("AutomationTelegramMatched", _bindingName);
                }

                if (_bindingStatus == "waiting")
                {
                    return StringCatalog.Get("AutomationTelegramWaiting");
                }

                if (_bindingStatus == "active")
                {
                    return _bindingName;
                }

                return StringCatalog.Get("AutomationTelegramNone");
            }
        }

        public AutomationChoice SelectedInterval
        {
            get => _interval;
            set { _interval = value; Notify(nameof(SelectedInterval)); Notify(nameof(ShowClock)); Notify(nameof(ShowDay)); Notify(nameof(ScheduleCaption)); }
        }

        public AutomationChoice SelectedDay
        {
            get => _day;
            set { _day = value; Notify(nameof(SelectedDay)); Notify(nameof(ScheduleCaption)); }
        }

        public CatalogModel SelectedModel
        {
            get => _model;
            set { _model = value; Notify(nameof(SelectedModel)); }
        }

        public bool ShowClock => SelectedInterval != null && SelectedInterval.Id != "manual" && SelectedInterval.Id != "hourly";
        public bool ShowDay => SelectedInterval != null && SelectedInterval.Id == "weekly";
        public bool ShowTelegram => SelectedDelivery != null && SelectedDelivery.Id == "telegram";
        public bool ShowTelegramLink => ShowTelegram && (_bindingStatus == "none" || _bindingStatus == "waiting");
        public bool ShowTelegramConfirm => ShowTelegram && _bindingStatus == "matched";
        public bool ShowTelegramUnlink => ShowTelegram && _bindingStatus == "active";
        public string ScheduleCaption
        {
            get
            {
                if (!ShowClock)
                {
                    return string.Empty;
                }

                var zoneId = _editingZone.Length > 0 ? _editingZone : TimeZoneInfo.Local.Id;
                var next = AutomationSchedule.NextRun(SelectedInterval.Id, ParseClock(Hour, 0, 23, 9), ParseClock(Minute, 0, 59, 0), SelectedDay == null ? 1 : SelectedDay.Day, DateTime.Now, zoneId);
                var when = next.HasValue ? AutomationSchedule.FormatWall(AutomationSchedule.FormatUtc(next.Value), zoneId, StringCatalog.Culture) : string.Empty;
                return when.Length == 0
                    ? AutomationSchedule.ZoneLabel(zoneId)
                    : AutomationSchedule.ZoneLabel(zoneId) + " · " + StringCatalog.Get("AutomationNextRun") + " " + when;
            }
        }

        public void Open()
        {
            IsOpen = true;
        }

        public void FillFromChat(string prompt, string folder, string modelId)
        {
            var text = (prompt ?? string.Empty).Trim();
            Prompt = text;
            Name = Trim(text, 48);
            Folder = folder ?? string.Empty;
            Status = string.Empty;
            CatalogModel match = null;
            if (!string.IsNullOrWhiteSpace(modelId))
            {
                foreach (var model in _chat.Models)
                {
                    if (string.Equals(model.Id, modelId, StringComparison.Ordinal))
                    {
                        match = model;
                        break;
                    }
                }
            }

            if (match == null) match = _chat.SelectedCatalog;
            if (match != null) SelectedModel = match;
            IsOpen = true;
        }

        public void Stop()
        {
            try { _run.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        public void OnSignedIn()
        {
            UseAccount(_accountId);
        }

        private void RefreshLabels()
        {
            var interval = _interval?.Id ?? "daily";
            var delivery = _delivery?.Id ?? "arni";
            var day = _day == null ? 1 : _day.Day;
            Intervals.Clear();
            Intervals.Add(new AutomationChoice("manual", StringCatalog.Get("AutomationManual")));
            Intervals.Add(new AutomationChoice("hourly", StringCatalog.Get("AutomationHourly")));
            Intervals.Add(new AutomationChoice("daily", StringCatalog.Get("AutomationDaily")));
            Intervals.Add(new AutomationChoice("weekdays", StringCatalog.Get("AutomationWeekdays")));
            Intervals.Add(new AutomationChoice("weekly", StringCatalog.Get("AutomationWeekly")));
            SelectedInterval = Find(Intervals, interval) ?? Intervals[2];
            Deliveries.Clear();
            Deliveries.Add(new AutomationChoice("arni", StringCatalog.Get("AutomationDeliveryArni")));
            Deliveries.Add(new AutomationChoice("telegram", StringCatalog.Get("AutomationDeliveryTelegram")));
            SelectedDelivery = Find(Deliveries, delivery) ?? Deliveries[0];
            Notify(nameof(ScheduleCaption));
            Days.Clear();
            for (var i = 0; i < 7; i++)
            {
                Days.Add(new AutomationChoice("day", StringCatalog.Get("AutomationDay" + i)) { Day = i });
            }

            SelectedDay = Days[Math.Max(0, Math.Min(6, day))];
            Notify(nameof(SubmitLabel));
            if (HistoryOpen)
            {
                FillHistory(FindItem(_historyId));
            }

            foreach (var row in Rows)
            {
                row.Refresh();
            }
        }

        private void Reload()
        {
            Rows.Clear();
            foreach (var item in _catalog.Items)
            {
                Rows.Add(new AutomationRow(this, item));
            }
        }

        private void Create()
        {
            var prompt = (Prompt ?? string.Empty).Trim();
            if (prompt.Length == 0)
            {
                Status = StringCatalog.Get("AutomationNeedPrompt");
                return;
            }

            if (_scoped && _accountId.Length == 0)
            {
                Status = StringCatalog.Get("AutomationSignedOut");
                return;
            }

            var delivery = SelectedDelivery?.Id ?? "arni";
            if (delivery == "telegram" && _bindingStatus != "active")
            {
                Status = StringCatalog.Get("AutomationTelegramNone");
                _ = LoadBindingAsync();
                return;
            }

            var interval = SelectedInterval?.Id ?? "manual";
            var hour = ParseClock(Hour, 0, 23, 9);
            var minute = ParseClock(Minute, 0, 59, 0);
            var day = SelectedDay?.Day ?? 1;
            var modelId = SelectedModel?.Id ?? _chat.SelectedModel ?? string.Empty;
            var existing = FindItem(_editingId);
            if (existing != null)
            {
                SaveExisting(existing, prompt, interval, hour, minute, day, modelId);
                return;
            }

            var zoneId = TimeZoneInfo.Local.Id;
            var next = AutomationSchedule.NextRun(interval, hour, minute, day, DateTime.Now, zoneId);
            var item = new StoredAutomation
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = string.IsNullOrWhiteSpace(Name) ? Trim(prompt, 48) : Name.Trim(),
                Prompt = prompt,
                Interval = interval,
                Hour = hour,
                Minute = minute,
                Day = day,
                Folder = Folder ?? string.Empty,
                ModelId = modelId,
                TimeZoneId = zoneId,
                Delivery = SelectedDelivery?.Id ?? "arni",
                Enabled = interval != "manual",
                NextRunAt = next.HasValue ? AutomationSchedule.FormatUtc(next.Value) : string.Empty,
            };
            _catalog.Items.Add(item);
            _catalog.Save();
            Rows.Add(new AutomationRow(this, item));
            ClearEditor();
        }

        private void PickFolder()
        {
            var window = System.Windows.Application.Current?.MainWindow;
            var owner = window == null ? IntPtr.Zero : new WindowInteropHelper(window).Handle;
            var start = string.IsNullOrEmpty(Folder) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Folder;
            var path = ProjectFolderPicker.Show(owner, StringCatalog.Get("FolderDialog"), start);
            if (!string.IsNullOrEmpty(path))
            {
                Folder = path;
            }
        }

        private async System.Threading.Tasks.Task DispatchAsync(bool catchUp)
        {
            if (_running)
            {
                return;
            }

            if (!_signedIn())
            {
                return;
            }

            if (catchUp)
            {
                if (_catchUpDone)
                {
                    return;
                }

                _catchUpDone = true;
            }

            foreach (var item in _catalog.Items)
            {
                if (!AutomationSchedule.IsDue(item.Enabled, item.NextRunAt, DateTime.UtcNow, item.Paused))
                {
                    continue;
                }

                await RunAsync(item, catchUp ? "catch_up" : "schedule").ConfigureAwait(true);
            }
        }

        internal async System.Threading.Tasks.Task RunAsync(StoredAutomation item, string trigger)
        {
            if (_running || item == null)
            {
                return;
            }

            if (!_signedIn())
            {
                Status = StringCatalog.Get("AutomationSignedOut");
                return;
            }

            _running = true;
            var catalog = _catalog;
            if (trigger != "manual")
            {
                var next = AutomationSchedule.NextRun(item.Interval, item.Hour, item.Minute, item.Day, DateTime.Now, item.TimeZoneId);
                item.NextRunAt = next.HasValue ? AutomationSchedule.FormatUtc(next.Value) : string.Empty;
            }

            var run = new StoredAutomationRun
            {
                Id = Guid.NewGuid().ToString("N"),
                Status = "running",
                Trigger = trigger,
                ModelId = item.ModelId ?? string.Empty,
                StartedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            };
            item.Runs.Insert(0, run);
            if (item.Runs.Count > 20)
            {
                item.Runs.RemoveAt(item.Runs.Count - 1);
            }

            catalog.Save();
            RefreshRow(item);
            IsOpen = false;
            var previous = _run;
            _run = new CancellationTokenSource(TimeSpan.FromMinutes(RunTimeoutMinutes));
            previous.Dispose();
            string error;
            try
            {
                error = await _chat.RunAutomationPromptAsync(item.Prompt, item.Folder, item.ModelId, _run.Token).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            run.CompletedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            if (error == "attention")
            {
                run.Status = "attention";
                run.Error = StringCatalog.Get("AutomationNeedsAttention");
            }
            else if (string.IsNullOrEmpty(error))
            {
                run.Status = "completed";
                run.Error = string.Empty;
            }
            else
            {
                run.Status = "failed";
                run.Error = error == "stopped" ? StringCatalog.Get("AutomationStopped") : error;
            }
            catalog.Save();
            _running = false;
            if (!ReferenceEquals(catalog, _catalog))
            {
                if (_accountId.Length > 0 && _signedIn() && !_catchUpDone)
                {
                    _ = DispatchAsync(true);
                }

                return;
            }

            if (string.IsNullOrEmpty(error) && item.Delivery == "telegram")
            {
                await SendDeliveryAsync(catalog, item, run);
            }
            else if (string.IsNullOrEmpty(error))
            {
                run.DeliveryStatus = "off";
                catalog.Save();
            }

            RefreshRow(item);
            if (_historyId == item.Id) FillHistory(item);
            Status = string.IsNullOrEmpty(error) ? StringCatalog.Get("AutomationDone") : run.Error;
        }

        internal void Delete(StoredAutomation item)
        {
            if (item != null && item.Id == _editingId) CancelEdit();
            if (item != null && item.Id == _historyId) CloseHistory();
            _catalog.Items.Remove(item);
            _catalog.Save();
            Reload();
        }

        internal void Pause(StoredAutomation item)
        {
            if (item == null || item.Interval == "manual")
            {
                return;
            }

            if (item.Paused || !item.Enabled)
            {
                item.Paused = false;
                item.Enabled = true;
                var next = AutomationSchedule.NextRun(item.Interval, item.Hour, item.Minute, item.Day, DateTime.Now, item.TimeZoneId);
                item.NextRunAt = next.HasValue ? AutomationSchedule.FormatUtc(next.Value) : string.Empty;
            }
            else
            {
                item.Paused = true;
            }

            _catalog.Save();
            RefreshRow(item);
        }

        internal void Edit(StoredAutomation item)
        {
            if (item == null)
            {
                return;
            }

            _editingId = item.Id;
            _editingZone = item.TimeZoneId ?? string.Empty;
            Name = item.Name;
            Prompt = item.Prompt;
            Folder = item.Folder ?? string.Empty;
            Hour = item.Hour.ToString(CultureInfo.InvariantCulture);
            Minute = item.Minute.ToString(CultureInfo.InvariantCulture);
            SelectedInterval = Find(Intervals, item.Interval) ?? Intervals[0];
            if (Days.Count > 0)
            {
                SelectedDay = Days[Math.Max(0, Math.Min(Days.Count - 1, item.Day))];
            }

            CatalogModel match = null;
            foreach (var model in _chat.Models)
            {
                if (string.Equals(model.Id, item.ModelId, StringComparison.Ordinal))
                {
                    match = model;
                    break;
                }
            }

            if (match != null) SelectedModel = match;
            SelectedDelivery = Find(Deliveries, string.IsNullOrEmpty(item.Delivery) ? "arni" : item.Delivery) ?? (Deliveries.Count == 0 ? null : Deliveries[0]);
            Status = string.Empty;
            IsOpen = true;
            Notify(nameof(IsEditing));
            Notify(nameof(SubmitLabel));
            Notify(nameof(ScheduleCaption));
        }

        internal void ShowHistory(StoredAutomation item)
        {
            if (item == null)
            {
                return;
            }

            if (_historyId == item.Id)
            {
                CloseHistory();
                return;
            }

            _historyId = item.Id;
            FillHistory(item);
            Notify(nameof(HistoryOpen));
            Notify(nameof(HistoryTitle));
            Notify(nameof(HistoryEmpty));
        }

        private void SaveExisting(StoredAutomation existing, string prompt, string interval, int hour, int minute, int day, string modelId)
        {
            existing.Name = string.IsNullOrWhiteSpace(Name) ? Trim(prompt, 48) : Name.Trim();
            existing.Prompt = prompt;
            existing.Interval = interval;
            existing.Hour = hour;
            existing.Minute = minute;
            existing.Day = day;
            existing.Folder = Folder ?? string.Empty;
            existing.ModelId = modelId;
            existing.Delivery = SelectedDelivery?.Id ?? "arni";
            if (interval == "manual")
            {
                existing.Enabled = false;
                existing.Paused = false;
                existing.NextRunAt = string.Empty;
            }
            else if (!existing.Paused && existing.Enabled)
            {
                var next = AutomationSchedule.NextRun(interval, hour, minute, day, DateTime.Now, existing.TimeZoneId);
                existing.NextRunAt = next.HasValue ? AutomationSchedule.FormatUtc(next.Value) : string.Empty;
            }

            _catalog.Save();
            RefreshRow(existing);
            if (_historyId == existing.Id) FillHistory(existing);
            ClearEditor();
        }

        private void ClearEditor()
        {
            _editingId = string.Empty;
            _editingZone = string.Empty;
            Prompt = string.Empty;
            Name = string.Empty;
            Status = string.Empty;
            Notify(nameof(IsEditing));
            Notify(nameof(SubmitLabel));
            Notify(nameof(ScheduleCaption));
        }

        private void CancelEdit()
        {
            ClearEditor();
        }

        private void CloseHistory()
        {
            _historyId = string.Empty;
            History.Clear();
            Notify(nameof(HistoryOpen));
            Notify(nameof(HistoryTitle));
            Notify(nameof(HistoryEmpty));
        }

        private StoredAutomation FindItem(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }

            foreach (var item in _catalog.Items)
            {
                if (item.Id == id)
                {
                    return item;
                }
            }

            return null;
        }

        private void FillHistory(StoredAutomation item)
        {
            History.Clear();
            if (item == null)
            {
                Notify(nameof(HistoryEmpty));
                return;
            }

            foreach (var run in item.Runs)
            {
                History.Add(HistoryLine(item, run));
            }

            Notify(nameof(HistoryEmpty));
            Notify(nameof(HistoryTitle));
        }

        private string HistoryLine(StoredAutomation item, StoredAutomationRun run)
        {
            var time = AutomationSchedule.FormatWall(run.StartedAt, item.TimeZoneId, StringCatalog.Culture);
            var trigger = run.Trigger == "schedule"
                ? StringCatalog.Get("AutomationTriggerSchedule")
                : run.Trigger == "catch_up"
                    ? StringCatalog.Get("AutomationTriggerCatchUp")
                    : StringCatalog.Get("AutomationTriggerManual");
            var model = ModelName(run.ModelId);
            var status = run.Status == "completed"
                ? StringCatalog.Get("AutomationDone")
                : run.Status == "running"
                    ? StringCatalog.Get("AutomationRunning")
                    : run.Status == "attention"
                        ? StringCatalog.Get("AutomationNeedsAttention")
                        : string.IsNullOrEmpty(run.Error) ? StringCatalog.Get("AutomationFailed") : run.Error;
            var delivery = DeliveryLabel(run);
            var line = model.Length == 0 ? time + " · " + trigger + " · " + status : time + " · " + trigger + " · " + model + " · " + status;
            return delivery.Length == 0 ? line : line + " · " + delivery;
        }

        private async System.Threading.Tasks.Task TickAsync()
        {
            await RetryDeliveriesAsync();
            await DispatchAsync(false);
        }

        private async System.Threading.Tasks.Task RetryDeliveriesAsync()
        {
            if (_telegram == null || _running || !_signedIn())
            {
                return;
            }

            var items = new StoredAutomation[_catalog.Items.Count];
            _catalog.Items.CopyTo(items, 0);
            foreach (var item in items)
            {
                foreach (var run in item.Runs)
                {
                    if (run.DeliveryStatus != "retry" && run.DeliveryStatus != "pending")
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(run.DeliveryRetryAt)
                        && DateTime.TryParse(run.DeliveryRetryAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                        && at.ToUniversalTime() > DateTime.UtcNow)
                    {
                        continue;
                    }

                    await SendDeliveryAsync(_catalog, item, run);
                }
            }
        }

        private async System.Threading.Tasks.Task SendDeliveryAsync(AutomationCatalog catalog, StoredAutomation item, StoredAutomationRun run)
        {
            if (_telegram == null || run == null)
            {
                return;
            }

            try
            {
                if (string.IsNullOrEmpty(run.DeliveryText))
                {
                    var when = AutomationSchedule.FormatWall(string.IsNullOrEmpty(run.CompletedAt) ? run.StartedAt : run.CompletedAt, item.TimeZoneId, StringCatalog.Culture);
                    run.DeliveryText = AutomationDeliveryText.Summary(item.Name, when, _chat.AutomationReply);
                }

                if (string.IsNullOrEmpty(run.BindingId))
                {
                    var binding = await _telegram.BindingAsync(CancellationToken.None);
                    if (binding.Status != "active" || string.IsNullOrEmpty(binding.BindingId))
                    {
                        run.DeliveryStatus = "failed";
                        run.DeliveryError = StringCatalog.Get("AutomationTelegramNone");
                        catalog.Save();
                        if (ReferenceEquals(catalog, _catalog))
                        {
                            RefreshRow(item);
                        }
                        return;
                    }

                    run.BindingId = binding.BindingId;
                    _bindingId = binding.BindingId;
                    _bindingName = binding.Name ?? string.Empty;
                    _bindingStatus = "active";
                }

                var result = await _telegram.DeliverAsync(run.Id, run.BindingId, run.DeliveryText, CancellationToken.None);
                run.DeliveryStatus = string.IsNullOrEmpty(result.Status) ? "unknown" : result.Status;
                run.DeliveryError = result.Error ?? string.Empty;
                run.DeliveryRetryAt = result.RetryAfter > 0
                    ? DateTime.UtcNow.AddSeconds(result.RetryAfter).ToString("o", CultureInfo.InvariantCulture)
                    : string.Empty;
                if (run.DeliveryStatus == "pending" && string.IsNullOrEmpty(run.DeliveryRetryAt))
                {
                    run.DeliveryRetryAt = DateTime.UtcNow.AddSeconds(15).ToString("o", CultureInfo.InvariantCulture);
                }
            }
            catch (Exception ex)
            {
                run.DeliveryStatus = "failed";
                run.DeliveryError = ex.Message;
                run.DeliveryRetryAt = string.Empty;
            }

            catalog.Save();
            if (ReferenceEquals(catalog, _catalog))
            {
                RefreshRow(item);
                if (_historyId == item.Id)
                {
                    FillHistory(item);
                }
            }
        }

        private async System.Threading.Tasks.Task LoadBindingAsync()
        {
            if (_telegram == null || !_signedIn())
            {
                return;
            }

            try
            {
                ApplyBinding(await _telegram.BindingAsync(CancellationToken.None));
            }
            catch (Exception ex)
            {
                Status = ex.Message;
            }
        }

        private async System.Threading.Tasks.Task LinkAsync()
        {
            if (_telegram == null)
            {
                return;
            }

            try
            {
                var state = await _telegram.StartAsync(CancellationToken.None);
                ApplyBinding(state);
                if (!string.IsNullOrEmpty(state.Url))
                {
                    ExternalBrowser.OpenTelegram(state.Url);
                }

                var watch = ++_bindWatch;
                _ = WatchBindingAsync(watch);
            }
            catch (Exception ex)
            {
                Status = ex.Message;
            }
        }

        private async System.Threading.Tasks.Task WatchBindingAsync(int watch)
        {
            for (var i = 0; i < 40 && watch == _bindWatch && _bindingStatus == "waiting"; i++)
            {
                await System.Threading.Tasks.Task.Delay(3000);
                if (watch != _bindWatch || _bindingStatus != "waiting")
                {
                    return;
                }

                try
                {
                    var state = await _telegram.BindingAsync(CancellationToken.None);
                    if (watch != _bindWatch)
                    {
                        return;
                    }

                    if (state.Status == "matched" || state.Status == "active")
                    {
                        ApplyBinding(state);
                        return;
                    }
                }
                catch (Exception)
                {
                    return;
                }
            }
        }

        private async System.Threading.Tasks.Task ConfirmAsync()
        {
            if (_telegram == null || _linkId.Length == 0)
            {
                return;
            }

            try
            {
                ApplyBinding(await _telegram.ConfirmAsync(_linkId, CancellationToken.None));
            }
            catch (Exception ex)
            {
                Status = ex.Message;
            }
        }

        private async System.Threading.Tasks.Task UnlinkAsync()
        {
            if (_telegram == null)
            {
                return;
            }

            try
            {
                await _telegram.UnlinkAsync(CancellationToken.None);
                _bindingStatus = "none";
                _bindingName = string.Empty;
                _bindingId = string.Empty;
                _linkId = string.Empty;
                Notify(nameof(ShowTelegramLink));
                Notify(nameof(ShowTelegramConfirm));
                Notify(nameof(ShowTelegramUnlink));
                Notify(nameof(DeliveryCaption));
                Notify(nameof(TelegramCaption));
            }
            catch (Exception ex)
            {
                Status = ex.Message;
            }
        }

        private void ApplyBinding(TelegramState state)
        {
            _bindingStatus = state == null || string.IsNullOrEmpty(state.Status) ? "none" : state.Status;
            _bindingName = state?.Name ?? string.Empty;
            if (!string.IsNullOrEmpty(state?.LinkId))
            {
                _linkId = state.LinkId;
            }

            if (!string.IsNullOrEmpty(state?.BindingId))
            {
                _bindingId = state.BindingId;
            }

            Notify(nameof(ShowTelegramLink));
            Notify(nameof(ShowTelegramConfirm));
            Notify(nameof(ShowTelegramUnlink));
            Notify(nameof(DeliveryCaption));
            Notify(nameof(TelegramCaption));
        }

        internal static string DeliveryLabel(StoredAutomationRun run)
        {
            if (run == null || string.IsNullOrEmpty(run.DeliveryStatus) || run.DeliveryStatus == "off")
            {
                return string.Empty;
            }

            if (run.DeliveryStatus == "sent")
            {
                return StringCatalog.Get("AutomationDeliverySent");
            }

            if (run.DeliveryStatus == "unknown")
            {
                return StringCatalog.Get("AutomationDeliveryUnknown");
            }

            if (run.DeliveryStatus == "retry" || run.DeliveryStatus == "pending")
            {
                return StringCatalog.Get("AutomationDeliveryPending");
            }

            if (run.DeliveryStatus == "cancelled")
            {
                return StringCatalog.Get("AutomationDeliveryCancelled");
            }

            return string.IsNullOrEmpty(run.DeliveryError)
                ? StringCatalog.Get("AutomationDeliveryFailed")
                : StringCatalog.Get("AutomationDeliveryFailed") + ": " + run.DeliveryError;
        }

        private string ModelName(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return string.Empty;
            }

            foreach (var model in _chat.Models)
            {
                if (string.Equals(model.Id, id, StringComparison.Ordinal))
                {
                    return string.IsNullOrWhiteSpace(model.Name) ? model.Id : model.Name;
                }
            }

            return id;
        }

        private void RefreshRow(StoredAutomation item)
        {
            foreach (var row in Rows)
            {
                if (row.Id == item.Id)
                {
                    row.Refresh();
                }
            }
        }

        private static AutomationChoice Find(ObservableCollection<AutomationChoice> choices, string id)
        {
            foreach (var choice in choices)
            {
                if (choice.Id == id)
                {
                    return choice;
                }
            }

            return null;
        }

        private static int ParseClock(string text, int min, int max, int fallback)
        {
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max ? value : fallback;
        }

        private static string Trim(string text, int length)
        {
            var line = text.Replace("\r", " ").Replace("\n", " ").Trim();
            return line.Length <= length ? line : line.Substring(0, length).TrimEnd();
        }
    }

    public sealed class AutomationChoice
    {
        public AutomationChoice(string id, string label)
        {
            Id = id;
            Label = label;
        }

        public string Id { get; }
        public string Label { get; }
        public int Day { get; set; }
    }

    public sealed class AutomationRow : ViewModelBase
    {
        private readonly AutomationListViewModel _owner;
        private readonly StoredAutomation _item;

        public AutomationRow(AutomationListViewModel owner, StoredAutomation item)
        {
            _owner = owner;
            _item = item;
            RunCommand = new RelayCommand(async () => await _owner.RunAsync(_item, "manual"));
            DeleteCommand = new RelayCommand(() => _owner.Delete(_item));
            PauseCommand = new RelayCommand(() => _owner.Pause(_item));
            EditCommand = new RelayCommand(() => _owner.Edit(_item));
            HistoryCommand = new RelayCommand(() => _owner.ShowHistory(_item));
        }

        public string Id => _item.Id;
        public string Title => _item.Name;
        public string Detail => Describe();
        public bool CanPause => _item.Interval != "manual";
        public string PauseLabel => StringCatalog.Get(_item.Paused || !_item.Enabled ? "AutomationResume" : "AutomationPause");
        public string RunToolTip => _item.Delivery == "telegram" ? StringCatalog.Get("AutomationRunSends") : string.Empty;
        public ICommand RunCommand { get; }
        public ICommand DeleteCommand { get; }
        public ICommand PauseCommand { get; }
        public ICommand EditCommand { get; }
        public ICommand HistoryCommand { get; }

        public void Refresh()
        {
            Notify(nameof(Title));
            Notify(nameof(Detail));
            Notify(nameof(CanPause));
            Notify(nameof(PauseLabel));
        }

        private string Describe()
        {
            var clock = _item.Hour.ToString("00", CultureInfo.InvariantCulture) + ":" + _item.Minute.ToString("00", CultureInfo.InvariantCulture);
            var when = _item.Interval switch
            {
                "hourly" => StringCatalog.Get("AutomationHourly"),
                "daily" => StringCatalog.Get("AutomationDaily") + " " + clock,
                "weekdays" => StringCatalog.Get("AutomationWeekdays") + " " + clock,
                "weekly" => StringCatalog.Get("AutomationDay" + Math.Max(0, Math.Min(6, _item.Day))) + " " + clock,
                _ => StringCatalog.Get("AutomationManual"),
            };
            var paused = _item.Interval != "manual" && (_item.Paused || !_item.Enabled) ? " · " + StringCatalog.Get("AutomationPaused") : string.Empty;
            var zone = string.IsNullOrEmpty(_item.TimeZoneId) || _item.Interval == "manual" ? string.Empty : " · " + AutomationSchedule.ZoneLabel(_item.TimeZoneId);
            var last = _item.Runs.Count == 0 ? string.Empty : " · " + StatusText(_item.Runs[0]);
            var delivery = _item.Runs.Count == 0 ? string.Empty : AutomationListViewModel.DeliveryLabel(_item.Runs[0]);
            if (delivery.Length > 0)
            {
                delivery = " · " + delivery;
            }
            var next = string.IsNullOrEmpty(_item.NextRunAt) ? string.Empty : " · " + StringCatalog.Get("AutomationNextRun") + " " + AutomationSchedule.FormatWall(_item.NextRunAt, _item.TimeZoneId, StringCatalog.Culture);
            return when + paused + zone + next + last + delivery;
        }

        private static string StatusText(StoredAutomationRun run)
        {
            if (run.Status == "completed")
            {
                return StringCatalog.Get("AutomationDone");
            }

            if (run.Status == "running")
            {
                return StringCatalog.Get("AutomationRunning");
            }

            if (run.Status == "attention")
            {
                return StringCatalog.Get("AutomationNeedsAttention");
            }

            return string.IsNullOrEmpty(run.Error) ? StringCatalog.Get("AutomationFailed") : run.Error;
        }
    }
}
