using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using ArniLite.Core;
using ArniLite.Storage;
using ArniLite.Windows;

namespace ArniLite
{
    public sealed class AgentBrowserViewModel : ViewModelBase, IDisposable, IBrowserPages
    {
        private readonly PreferencesStore _store;
        private readonly AgentBrowserGate _gate;
        private readonly List<BrowserInstall> _installed = new List<BrowserInstall>();
        private IAgentBrowser _browser;
        private BrowserInstall _selected;
        private string _errorCode = string.Empty;
        private string _product = string.Empty;
        private bool _busy;
        private int _generation;

        public AgentBrowserViewModel(OsFacts os, PreferencesStore store, Func<IAgentBrowser> create)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _gate = new AgentBrowserGate(os, create ?? (() => null));
            CheckCommand = new RelayCommand(() => { _ = CheckAsync(); }, () => CanCheck);
            if (IsSupported)
            {
                Reload(InstalledBrowsers.Find());
            }

            StringCatalog.LanguageChanged += OnLanguageChanged;
        }

        public ICommand CheckCommand { get; }
        public IBrowserPages Pages => IsSupported && Enabled ? this : null;
        public bool IsSupported => _gate.IsSupported;
        public IList<BrowserInstall> Installed => _installed;
        public bool HasChoice => _installed.Count > 1;
        public bool ShowOnlyBrowser => _installed.Count == 1;
        public bool ShowMissing => IsSupported && _installed.Count == 0;
        public string OnlyBrowser => _installed.Count == 1 ? _installed[0].Name : string.Empty;
        public string Unavailable => ShowMissing ? StringCatalog.Get("AgentBrowserMissing") : string.Empty;
        public bool CanEnable => IsSupported && _installed.Count > 0;
        public bool CanCheck => CanEnable && Enabled && !_busy;
        public bool HasVersion => _product.Length > 0;
        public bool HasError => _errorCode.Length > 0;
        public string Version => _product.Length == 0 ? string.Empty : StringCatalog.Get("AgentBrowserVersion", _product);
        public string Error => _errorCode.Length == 0 ? string.Empty : StringCatalog.Get(ErrorKey(_errorCode));

        public BrowserInstall Selected
        {
            get => _selected;
            set
            {
                if (value == null || ReferenceEquals(value, _selected))
                {
                    return;
                }

                _selected = value;
                _store.Value.AgentBrowserKind = value.Kind;
                Save();
                Notify(nameof(Selected));
            }
        }

        public bool Enabled
        {
            get => IsSupported && _store.Value.AgentBrowserEnabled;
            set
            {
                if (!IsSupported || _store.Value.AgentBrowserEnabled == value)
                {
                    return;
                }

                _store.Value.AgentBrowserEnabled = value;
                Save();
                Notify(nameof(Enabled));
                Notify(nameof(CanCheck));
                (CheckCommand as RelayCommand)?.Raise();
                if (!value)
                {
                    _generation++;
                    _busy = false;
                    CloseBrowser();
                    ClearStatus();
                    Notify(nameof(CanEnable));
                    return;
                }

                _ = CheckAsync();
            }
        }

        public void Refresh()
        {
            if (!IsSupported)
            {
                return;
            }

            Reload(InstalledBrowsers.Find());
        }

        public async Task CheckAsync()
        {
            if (!IsSupported || _busy || !Enabled)
            {
                return;
            }

            var generation = ++_generation;
            var selected = _selected;
            if (selected == null)
            {
                SetError(BrowserProbeCode.Missing);
                return;
            }

            var browser = Browser();
            if (browser == null)
            {
                return;
            }

            _busy = true;
            NotifyBusy();
            try
            {
                var result = await browser.ProbeAsync(selected.Kind, selected.Path, Profile(selected.Kind), System.Threading.CancellationToken.None).ConfigureAwait(true);
                if (generation != _generation || !Enabled)
                {
                    return;
                }

                if (result.Ok)
                {
                    SetVersion(result.Product);
                }
                else
                {
                    SetError(result.Error);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                DiagnosticLog.Current.Write("agent_browser_failed", phase: BrowserProbeCode.Launch, exception: ex);
                if (generation == _generation && Enabled)
                {
                    SetError(BrowserProbeCode.Launch);
                }
            }
            finally
            {
                if (generation == _generation)
                {
                    _busy = false;
                    NotifyBusy();
                }
            }
        }

        public Task<BrowserPage> OpenAsync(string url, CancellationToken cancellationToken)
        {
            var browser = Browser() as EdgeChromeBrowser;
            var selected = _selected;
            if (!IsSupported || !Enabled || browser == null || selected == null)
            {
                return Task.FromResult(BrowserPage.Fail(BrowserProbeCode.Missing));
            }

            return browser.OpenPageAsync(selected.Kind, selected.Path, Profile(selected.Kind), url, cancellationToken);
        }

        public Task<BrowserPage> ReadAsync(string tab, CancellationToken cancellationToken)
        {
            var browser = Browser() as EdgeChromeBrowser;
            var selected = _selected;
            if (!IsSupported || !Enabled || browser == null || selected == null)
            {
                return Task.FromResult(BrowserPage.Fail(BrowserProbeCode.Missing));
            }

            return browser.ReadPageAsync(selected.Kind, selected.Path, Profile(selected.Kind), tab, cancellationToken);
        }

        public Task<BrowserTarget> DescribeAsync(string tab, int snapshot, string reference, CancellationToken cancellationToken)
        {
            var browser = Browser() as EdgeChromeBrowser;
            var selected = _selected;
            if (!IsSupported || !Enabled || browser == null || selected == null)
            {
                return Task.FromResult(BrowserTarget.Fail(BrowserProbeCode.Missing));
            }

            return browser.DescribeAsync(selected.Kind, selected.Path, Profile(selected.Kind), tab, snapshot, reference, cancellationToken);
        }

        public Task<BrowserPage> ClickAsync(string tab, int snapshot, string reference, CancellationToken cancellationToken)
        {
            var browser = Browser() as EdgeChromeBrowser;
            var selected = _selected;
            if (!IsSupported || !Enabled || browser == null || selected == null)
            {
                return Task.FromResult(BrowserPage.Fail(BrowserProbeCode.Missing));
            }

            return browser.ClickAsync(selected.Kind, selected.Path, Profile(selected.Kind), tab, snapshot, reference, cancellationToken);
        }

        public Task<BrowserTypeResult> TypeAsync(string tab, int snapshot, string reference, string text, CancellationToken cancellationToken)
        {
            var browser = Browser() as EdgeChromeBrowser;
            var selected = _selected;
            if (!IsSupported || !Enabled || browser == null || selected == null)
            {
                return Task.FromResult(BrowserTypeResult.Fail(BrowserProbeCode.Missing));
            }

            return browser.TypeAsync(selected.Kind, selected.Path, Profile(selected.Kind), tab, snapshot, reference, text, cancellationToken);
        }

        public void Dispose()
        {
            StringCatalog.LanguageChanged -= OnLanguageChanged;
            _generation++;
            CloseBrowser();
        }

        private IAgentBrowser Browser()
        {
            if (_browser != null)
            {
                return _browser;
            }

            _browser = _gate.Open();
            return _browser;
        }

        private void CloseBrowser()
        {
            var browser = _browser;
            _browser = null;
            browser?.Close();
        }

        private void Reload(IList<BrowserInstall> found)
        {
            _installed.Clear();
            for (var i = 0; i < found.Count; i++)
            {
                _installed.Add(found[i]);
            }

            var preferred = BrowserInstall.Normalize(_store.Value.AgentBrowserKind);
            BrowserInstall selected = null;
            for (var i = 0; i < _installed.Count; i++)
            {
                if (_installed[i].Kind == preferred)
                {
                    selected = _installed[i];
                    break;
                }
            }

            if (selected == null && _installed.Count > 0)
            {
                selected = _installed[0];
                _store.Value.AgentBrowserKind = selected.Kind;
                Save();
            }

            _selected = selected;
            Notify(nameof(Installed));
            Notify(nameof(Selected));
            Notify(nameof(HasChoice));
            Notify(nameof(ShowOnlyBrowser));
            Notify(nameof(ShowMissing));
            Notify(nameof(OnlyBrowser));
            Notify(nameof(Unavailable));
            Notify(nameof(CanEnable));
            Notify(nameof(CanCheck));
            Notify(nameof(Enabled));
            (CheckCommand as RelayCommand)?.Raise();
        }

        private void SetVersion(string product)
        {
            _product = product ?? string.Empty;
            _errorCode = string.Empty;
            Notify(nameof(Version));
            Notify(nameof(HasVersion));
            Notify(nameof(Error));
            Notify(nameof(HasError));
        }

        private void SetError(string code)
        {
            _product = string.Empty;
            _errorCode = string.IsNullOrEmpty(code) ? BrowserProbeCode.Launch : code;
            Notify(nameof(Version));
            Notify(nameof(HasVersion));
            Notify(nameof(Error));
            Notify(nameof(HasError));
        }

        private void ClearStatus()
        {
            _product = string.Empty;
            _errorCode = string.Empty;
            Notify(nameof(Version));
            Notify(nameof(HasVersion));
            Notify(nameof(Error));
            Notify(nameof(HasError));
        }

        private void NotifyBusy()
        {
            Notify(nameof(CanEnable));
            Notify(nameof(CanCheck));
            (CheckCommand as RelayCommand)?.Raise();
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            Notify(nameof(Unavailable));
            Notify(nameof(Version));
            Notify(nameof(Error));
        }

        private void Save()
        {
            try
            {
                _store.Save();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                DiagnosticLog.Current.Write("preferences_save_failed", exception: ex);
            }
        }

        private static string Profile(string kind)
        {
            var folder = BrowserInstall.Normalize(kind);
            if (folder.Length == 0)
            {
                folder = BrowserInstall.Edge;
            }

            return Path.Combine(AppPaths.DataDirectory, "browser-profile", folder);
        }

        private static string ErrorKey(string code)
        {
            switch (code)
            {
                case BrowserProbeCode.Missing: return "AgentBrowserMissing";
                case BrowserProbeCode.Policy: return "AgentBrowserPolicy";
                case BrowserProbeCode.Port: return "AgentBrowserPort";
                case BrowserProbeCode.Closed: return "AgentBrowserClosed";
                default: return "AgentBrowserLaunch";
            }
        }
    }
}
