using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArniLite.Core;
using ArniLite.Storage;
using Newtonsoft.Json.Linq;

namespace ArniLite.Windows
{
    public sealed class EdgeChromeBrowser : IAgentBrowser
    {
        private static readonly TimeSpan PortWait = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan ConnectAttempt = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan VersionWait = TimeSpan.FromSeconds(10);

        private readonly object _state = new object();
        private readonly SemaphoreSlim _probe = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, AgentTab> _tabs = new Dictionary<string, AgentTab>(StringComparer.Ordinal);
        private BrowserProcess _process;
        private CdpSession _session;
        private string _executable = string.Empty;
        private string _profile = string.Empty;
        private Uri _endpoint;
        private int _closed;

        public async Task<BrowserProbe> ProbeAsync(string kind, string executable, string profileDirectory, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
            {
                return BrowserProbe.Fail(BrowserProbeCode.Missing);
            }

            if (RemoteDebugging.IsDenied(DebuggingPolicy.RemoteDebuggingAllowed(kind)))
            {
                return BrowserProbe.Fail(BrowserProbeCode.Policy);
            }

            ThrowIfClosed();
            await _probe.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ThrowIfClosed();
                var same = false;
                lock (_state)
                {
                    same = _process != null && !_process.HasExited
                        && string.Equals(_executable, executable, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(_profile, profileDirectory, StringComparison.OrdinalIgnoreCase);
                }

                if (same)
                {
                    var existing = await TryVersionAsync(cancellationToken).ConfigureAwait(false);
                    if (existing != null && existing.Ok)
                    {
                        return existing;
                    }

                    if (Volatile.Read(ref _closed) == 1)
                    {
                        throw new OperationCanceledException();
                    }
                }

                Directory.CreateDirectory(profileDirectory);
                BrowserProcess process = null;
                for (var launch = 0; launch < 2; launch++)
                {
                StopProcess();
                ThrowIfClosed();
                var started = DateTime.UtcNow;
                try
                {
                    process = BrowserProcess.Start(executable, BrowserLaunch.Arguments(profileDirectory), profileDirectory);
                    if (Volatile.Read(ref _closed) == 1)
                    {
                        process.Kill();
                        throw new OperationCanceledException();
                    }
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    DiagnosticLog.Current.Write("agent_browser_failed", phase: BrowserProbeCode.Launch, exception: ex);
                    return BrowserProbe.Fail(BrowserProbeCode.Launch);
                }

                lock (_state)
                {
                    _process = process;
                    _executable = executable;
                    _profile = profileDirectory;
                    _endpoint = null;
                }

                var deadline = started + PortWait;
                var exited = false;
                while (DateTime.UtcNow < deadline)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ThrowIfClosed();
                    if (process.HasExited)
                    {
                        exited = true;
                        break;
                    }

                    if (TryReadFreshPort(profileDirectory, started, out var endpoint))
                    {
                        lock (_state)
                        {
                            _endpoint = endpoint;
                        }

                        var connected = await TryVersionAsync(cancellationToken).ConfigureAwait(false);
                        if (connected != null && connected.Ok)
                        {
                            return connected;
                        }

                        if (Volatile.Read(ref _closed) == 1)
                        {
                            throw new OperationCanceledException();
                        }
                    }

                    await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                }

                if (exited && launch == 0)
                {
                    await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                StopProcess();
                return BrowserProbe.Fail(exited ? BrowserProbeCode.Launch : BrowserProbeCode.Port);
                }

                return BrowserProbe.Fail(BrowserProbeCode.Launch);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Current.Write("agent_browser_failed", phase: BrowserProbeCode.Launch, exception: ex);
                StopProcess();
                return BrowserProbe.Fail(BrowserProbeCode.Launch);
            }
            finally
            {
                _probe.Release();
            }
        }

        public async Task<BrowserPage> OpenPageAsync(string kind, string executable, string profileDirectory, string url, CancellationToken cancellationToken)
        {
            var ready = await ProbeAsync(kind, executable, profileDirectory, cancellationToken).ConfigureAwait(false);
            if (!ready.Ok)
            {
                return BrowserPage.Fail(ready.Error);
            }

            await _probe.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ThrowIfClosed();
                var created = await CommandAsync("Target.createTarget", null, "{\"url\":" + JsonString(url) + "}", cancellationToken).ConfigureAwait(false);
                var targetId = Field(created.ResultJson, "targetId");
                if (!created.Ok || targetId.Length == 0)
                {
                    return BrowserPage.Fail(created.Ok ? BrowserProbeCode.Closed : created.Error);
                }

                var tab = new AgentTab { TargetId = targetId, Url = BrowserAddress.ForLog(new Uri(url)) };
                var sessionId = await AttachAsync(tab, cancellationToken).ConfigureAwait(false);
                if (sessionId.Length == 0)
                {
                    return BrowserPage.Fail(BrowserProbeCode.Closed);
                }

                await CommandAsync("Accessibility.enable", sessionId, null, cancellationToken).ConfigureAwait(false);
                await WaitUntilReadyAsync(sessionId, cancellationToken).ConfigureAwait(false);
                var page = await SnapshotWhenPresentAsync(tab, sessionId, cancellationToken).ConfigureAwait(false);
                if (page.Ok)
                {
                    lock (_state)
                    {
                        _tabs[tab.TargetId] = tab;
                    }
                }

                return page;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Current.Write("agent_browser_failed", phase: BrowserProbeCode.Launch, exception: ex);
                return BrowserPage.Fail(BrowserProbeCode.Launch);
            }
            finally
            {
                _probe.Release();
            }
        }

        public async Task<BrowserPage> ReadPageAsync(string kind, string executable, string profileDirectory, string tabId, CancellationToken cancellationToken)
        {
            var ready = await ProbeAsync(kind, executable, profileDirectory, cancellationToken).ConfigureAwait(false);
            if (!ready.Ok)
            {
                return BrowserPage.Fail(ready.Error);
            }

            await _probe.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ThrowIfClosed();
                AgentTab tab;
                lock (_state)
                {
                    _tabs.TryGetValue(tabId ?? string.Empty, out tab);
                }

                if (tab == null)
                {
                    return BrowserPage.Fail("tab");
                }

                var sessionId = await AttachAsync(tab, cancellationToken).ConfigureAwait(false);
                if (sessionId.Length == 0)
                {
                    return BrowserPage.Fail(BrowserProbeCode.Closed);
                }

                await CommandAsync("Accessibility.enable", sessionId, null, cancellationToken).ConfigureAwait(false);
                return await SnapshotAsync(tab, sessionId, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Current.Write("agent_browser_failed", phase: BrowserProbeCode.Closed, exception: ex);
                return BrowserPage.Fail(BrowserProbeCode.Closed);
            }
            finally
            {
                _probe.Release();
            }
        }

        public async Task<BrowserTarget> DescribeAsync(string kind, string executable, string profileDirectory, string tabId, int snapshot, string reference, CancellationToken cancellationToken)
        {
            var ready = await ProbeAsync(kind, executable, profileDirectory, cancellationToken).ConfigureAwait(false);
            if (!ready.Ok)
            {
                return BrowserTarget.Fail(ready.Error);
            }

            await _probe.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ThrowIfClosed();
                if (!TryRef(tabId, snapshot, reference, out var tab, out var binding, out var error))
                {
                    return BrowserTarget.Fail(error);
                }

                var sessionId = await AttachAsync(tab, cancellationToken).ConfigureAwait(false);
                if (sessionId.Length == 0)
                {
                    return BrowserTarget.Fail(BrowserProbeCode.Closed);
                }

                var field = await InspectAsync(sessionId, binding.BackendNodeId, cancellationToken).ConfigureAwait(false);
                var sensitive = field.Inspected && BrowserAction.IsSensitive(field.Type, field.Autocomplete, binding.Name);
                var editable = field.Inspected && field.Editable;
                return BrowserTarget.Ready(binding.Role, binding.Name, tab.Url, binding.Expanded, editable, sensitive, field.Inspected);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Current.Write("agent_browser_failed", phase: BrowserProbeCode.Closed, exception: ex);
                return BrowserTarget.Fail(BrowserProbeCode.Closed);
            }
            finally
            {
                _probe.Release();
            }
        }

        public async Task<BrowserPage> ClickAsync(string kind, string executable, string profileDirectory, string tabId, int snapshot, string reference, CancellationToken cancellationToken)
        {
            var ready = await ProbeAsync(kind, executable, profileDirectory, cancellationToken).ConfigureAwait(false);
            if (!ready.Ok)
            {
                return BrowserPage.Fail(ready.Error);
            }

            await _probe.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ThrowIfClosed();
                if (!TryRef(tabId, snapshot, reference, out var tab, out var binding, out var error))
                {
                    return BrowserPage.Fail(error);
                }

                if (binding.BackendNodeId == 0)
                {
                    return BrowserPage.Fail("snapshot");
                }

                var sessionId = await AttachAsync(tab, cancellationToken).ConfigureAwait(false);
                if (sessionId.Length == 0)
                {
                    return BrowserPage.Fail(BrowserProbeCode.Closed);
                }

                await CommandAsync("DOM.scrollIntoViewIfNeeded", sessionId, "{\"backendNodeId\":" + binding.BackendNodeId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", cancellationToken).ConfigureAwait(false);
                var box = await CommandAsync("DOM.getBoxModel", sessionId, "{\"backendNodeId\":" + binding.BackendNodeId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", cancellationToken).ConfigureAwait(false);
                if (!box.Ok || !TryCenter(box.ResultJson, out var x, out var y))
                {
                    return BrowserPage.Fail("visible");
                }

                await MouseAsync(sessionId, x, y, cancellationToken).ConfigureAwait(false);
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                return await SnapshotAsync(tab, sessionId, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Current.Write("agent_browser_failed", phase: BrowserProbeCode.Closed, exception: ex);
                return BrowserPage.Fail(BrowserProbeCode.Closed);
            }
            finally
            {
                _probe.Release();
            }
        }

        public async Task<BrowserTypeResult> TypeAsync(string kind, string executable, string profileDirectory, string tabId, int snapshot, string reference, string text, CancellationToken cancellationToken)
        {
            var ready = await ProbeAsync(kind, executable, profileDirectory, cancellationToken).ConfigureAwait(false);
            if (!ready.Ok)
            {
                return BrowserTypeResult.Fail(ready.Error);
            }

            var typed = text ?? string.Empty;
            if (typed.Length > 2000)
            {
                return BrowserTypeResult.Fail("The text is too long.");
            }

            await _probe.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ThrowIfClosed();
                if (!TryRef(tabId, snapshot, reference, out var tab, out var binding, out var error))
                {
                    return BrowserTypeResult.Fail(error);
                }

                if (binding.BackendNodeId == 0)
                {
                    return BrowserTypeResult.Fail("snapshot");
                }

                var sessionId = await AttachAsync(tab, cancellationToken).ConfigureAwait(false);
                if (sessionId.Length == 0)
                {
                    return BrowserTypeResult.Fail(BrowserProbeCode.Closed);
                }

                var field = await InspectAsync(sessionId, binding.BackendNodeId, cancellationToken).ConfigureAwait(false);
                if (!field.Inspected)
                {
                    return BrowserTypeResult.Fail("The field could not be checked.");
                }

                if (BrowserAction.IsSensitive(field.Type, field.Autocomplete, binding.Name))
                {
                    return BrowserTypeResult.Fail("sensitive");
                }

                if (!field.Editable)
                {
                    return BrowserTypeResult.Fail("editable");
                }

                await CommandAsync("DOM.scrollIntoViewIfNeeded", sessionId, "{\"backendNodeId\":" + binding.BackendNodeId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", cancellationToken).ConfigureAwait(false);
                var focused = await CommandAsync("DOM.focus", sessionId, "{\"backendNodeId\":" + binding.BackendNodeId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", cancellationToken).ConfigureAwait(false);
                if (!focused.Ok)
                {
                    return BrowserTypeResult.Fail(BrowserProbeCode.Closed);
                }

                await SelectAllAsync(sessionId, cancellationToken).ConfigureAwait(false);
                if (typed.Length == 0)
                {
                    await KeyAsync(sessionId, "Backspace", "Backspace", 8, 0, null, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    var inserted = await CommandAsync("Input.insertText", sessionId, "{\"text\":" + JsonString(typed) + "}", cancellationToken).ConfigureAwait(false);
                    if (!inserted.Ok)
                    {
                        return BrowserTypeResult.Fail(BrowserProbeCode.Closed);
                    }
                }

                var actual = await ReadValueAsync(sessionId, binding.BackendNodeId, cancellationToken).ConfigureAwait(false);
                if (!BrowserAction.ValuesMatch(typed, actual) && typed.Length > 0)
                {
                    await SelectAllAsync(sessionId, cancellationToken).ConfigureAwait(false);
                    await KeyAsync(sessionId, "Backspace", "Backspace", 8, 0, null, cancellationToken).ConfigureAwait(false);
                    await TypeCharsAsync(sessionId, typed, cancellationToken).ConfigureAwait(false);
                    actual = await ReadValueAsync(sessionId, binding.BackendNodeId, cancellationToken).ConfigureAwait(false);
                }

                var page = await SnapshotAsync(tab, sessionId, cancellationToken).ConfigureAwait(false);
                if (!BrowserAction.ValuesMatch(typed, actual))
                {
                    return BrowserTypeResult.Mismatch(typed, actual, page.Ok ? page : null);
                }

                return BrowserTypeResult.Done(actual, page.Ok ? page : BrowserPage.Ready(tab.TargetId, tab.Snapshot, tab.Url, string.Empty, false));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Current.Write("agent_browser_failed", phase: "type", exception: ex);
                return BrowserTypeResult.Fail(BrowserProbeCode.Closed);
            }
            finally
            {
                _probe.Release();
            }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1)
            {
                return;
            }

            StopProcess();
        }

        public void Dispose() => Close();

        private async Task<BrowserProbe> TryVersionAsync(CancellationToken cancellationToken)
        {
            Uri endpoint;
            CdpSession session;
            lock (_state)
            {
                endpoint = _endpoint;
                session = _session;
            }

            if (endpoint == null && !string.IsNullOrEmpty(_profile) && TryReadAnyPort(_profile, out endpoint))
            {
                lock (_state)
                {
                    _endpoint = endpoint;
                }
            }

            if (endpoint == null)
            {
                return null;
            }

            try
            {
                if (session == null)
                {
                    var transport = new WebSocketCdpTransport();
                    session = new CdpSession(transport);
                    using (var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        connect.CancelAfter(ConnectAttempt);
                        await session.ConnectAsync(endpoint, connect.Token).ConfigureAwait(false);
                    }

                    lock (_state)
                    {
                        if (Volatile.Read(ref _closed) == 1)
                        {
                            session.Dispose();
                            throw new OperationCanceledException();
                        }

                        _session = session;
                    }
                }

                CdpReply reply;
                using (var version = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    version.CancelAfter(VersionWait);
                    reply = await session.CallAsync("Browser.getVersion", null, version.Token).ConfigureAwait(false);
                }

                if (!reply.Ok || string.IsNullOrEmpty(reply.Product))
                {
                    DropSocket();
                    return BrowserProbe.Fail(BrowserProbeCode.Closed);
                }

                return BrowserProbe.Success(reply.Product);
            }
            catch (OperationCanceledException)
            {
                if (!ReferenceEquals(session, _session))
                {
                    session?.Dispose();
                }

                if (cancellationToken.IsCancellationRequested || Volatile.Read(ref _closed) == 1)
                {
                    throw;
                }

                DropSocket();
                return null;
            }
            catch (Exception)
            {
                if (!ReferenceEquals(session, _session))
                {
                    session?.Dispose();
                }

                DropSocket();
                return null;
            }
        }

        private static bool TryReadFreshPort(string profileDirectory, DateTime startedUtc, out Uri endpoint)
        {
            endpoint = null;
            return TryReadPort(profileDirectory, out var port, out var path, out var written)
                && DevToolsActivePort.IsFresh(written, startedUtc)
                && DevToolsActivePort.TryEndpoint(port, path, out endpoint);
        }

        private static bool TryReadAnyPort(string profileDirectory, out Uri endpoint)
        {
            endpoint = null;
            return TryReadPort(profileDirectory, out var port, out var path, out _)
                && DevToolsActivePort.TryEndpoint(port, path, out endpoint);
        }

        private static bool TryReadPort(string profileDirectory, out int port, out string browserPath, out DateTime writtenUtc)
        {
            port = 0;
            browserPath = string.Empty;
            writtenUtc = DateTime.MinValue;
            var file = Path.Combine(profileDirectory, "DevToolsActivePort");
            try
            {
                if (!File.Exists(file))
                {
                    return false;
                }

                writtenUtc = File.GetLastWriteTimeUtc(file);
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    return DevToolsActivePort.TryParse(reader.ReadToEnd(), out port, out browserPath);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private void DropSocket()
        {
            CdpSession session;
            lock (_state)
            {
                session = _session;
                _session = null;
            }

            session?.Dispose();
        }

        private async Task<string> AttachAsync(AgentTab tab, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrEmpty(tab.SessionId))
            {
                var ping = await CommandAsync("Runtime.evaluate", tab.SessionId, "{\"expression\":\"1\",\"returnByValue\":true}", cancellationToken).ConfigureAwait(false);
                if (ping.Ok)
                {
                    return tab.SessionId;
                }
            }

            var attached = await CommandAsync("Target.attachToTarget", null, "{\"targetId\":" + JsonString(tab.TargetId) + ",\"flatten\":true}", cancellationToken).ConfigureAwait(false);
            var sessionId = Field(attached.ResultJson, "sessionId");
            if (!attached.Ok || sessionId.Length == 0)
            {
                tab.SessionId = string.Empty;
                return string.Empty;
            }

            tab.SessionId = sessionId;
            return sessionId;
        }

        private async Task WaitUntilReadyAsync(string sessionId, CancellationToken cancellationToken)
        {
            for (var attempt = 0; attempt < 40; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfClosed();
                var state = await CommandAsync("Runtime.evaluate", sessionId, "{\"expression\":\"document.readyState+'|'+location.href\",\"returnByValue\":true}", cancellationToken).ConfigureAwait(false);
                var value = Nested(state.ResultJson, "result", "value");
                var split = (value ?? string.Empty).Split('|');
                if (split.Length >= 2
                    && (split[0] == "complete" || split[0] == "interactive")
                    && split[1].IndexOf("about:", StringComparison.Ordinal) != 0)
                {
                    return;
                }

                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task<BrowserPage> SnapshotWhenPresentAsync(AgentTab tab, string sessionId, CancellationToken cancellationToken)
        {
            BrowserPage page = null;
            for (var attempt = 0; attempt < 10; attempt++)
            {
                page = await SnapshotAsync(tab, sessionId, cancellationToken).ConfigureAwait(false);
                if (!page.Ok || page.Tree.Length > 0)
                {
                    return page;
                }

                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }

            return page;
        }

        private async Task<BrowserPage> SnapshotAsync(AgentTab tab, string sessionId, CancellationToken cancellationToken)
        {
            var tree = await CommandAsync("Accessibility.getFullAXTree", sessionId, null, cancellationToken).ConfigureAwait(false);
            if (!tree.Ok)
            {
                tab.SessionId = string.Empty;
                return BrowserPage.Fail(string.IsNullOrEmpty(tree.Error) ? BrowserProbeCode.Closed : tree.Error);
            }

            var nodes = AxTree.Parse(tree.ResultJson);
            var text = AxSnapshot.Format(nodes, AttachmentText.MaxChars, out var truncated, out var bindings);
            tab.Snapshot++;
            tab.Refs.Clear();
            for (var i = 0; i < bindings.Count; i++)
            {
                tab.Refs[bindings[i].Ref] = bindings[i];
            }

            return BrowserPage.Ready(tab.TargetId, tab.Snapshot, tab.Url, text, truncated);
        }

        private bool TryRef(string tabId, int snapshot, string reference, out AgentTab tab, out AxBinding binding, out string error)
        {
            binding = null;
            error = string.Empty;
            lock (_state)
            {
                _tabs.TryGetValue(tabId ?? string.Empty, out tab);
            }

            if (tab == null)
            {
                error = "tab";
                return false;
            }

            if (snapshot != tab.Snapshot || string.IsNullOrWhiteSpace(reference) || !tab.Refs.TryGetValue(reference.Trim(), out binding))
            {
                error = "snapshot";
                return false;
            }

            return true;
        }

        private async Task<FieldInfo> InspectAsync(string sessionId, int backendNodeId, CancellationToken cancellationToken)
        {
            var resolved = await CommandAsync("DOM.resolveNode", sessionId, "{\"backendNodeId\":" + backendNodeId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", cancellationToken).ConfigureAwait(false);
            var objectId = ObjectId(resolved.ResultJson);
            if (!resolved.Ok || objectId.Length == 0)
            {
                return FieldInfo.Missing;
            }

            const string script = "function(){var el=this;var type=String(el.type||'').toLowerCase();var auto='';try{auto=String(el.getAttribute('autocomplete')||'').toLowerCase();}catch(e){}var tag=String(el.tagName||'').toUpperCase();var blocked=type==='button'||type==='submit'||type==='reset'||type==='checkbox'||type==='radio'||type==='file'||type==='hidden'||type==='image'||type==='color'||type==='range';var editable=!el.disabled&&!el.readOnly&&(el.isContentEditable===true||tag==='TEXTAREA'||(tag==='INPUT'&&!blocked));var value='';if((tag==='INPUT'||tag==='TEXTAREA')&&el.value!=null)value=String(el.value);else if(el.innerText)value=String(el.innerText);return {type:type,autocomplete:auto,editable:!!editable,value:value};}";
            var called = await CommandAsync("Runtime.callFunctionOn", sessionId, "{\"objectId\":" + JsonString(objectId) + ",\"functionDeclaration\":" + JsonString(script) + ",\"returnByValue\":true}", cancellationToken).ConfigureAwait(false);
            return called.Ok ? FieldInfo.Read(called.ResultJson) : FieldInfo.Missing;
        }

        private async Task<string> ReadValueAsync(string sessionId, int backendNodeId, CancellationToken cancellationToken)
        {
            var field = await InspectAsync(sessionId, backendNodeId, cancellationToken).ConfigureAwait(false);
            return field.Inspected ? field.Value : string.Empty;
        }

        private async Task MouseAsync(string sessionId, double x, double y, CancellationToken cancellationToken)
        {
            var point = x.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"y\":" + y.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await CommandAsync("Input.dispatchMouseEvent", sessionId, "{\"type\":\"mouseMoved\",\"x\":" + point + "}", cancellationToken).ConfigureAwait(false);
            await CommandAsync("Input.dispatchMouseEvent", sessionId, "{\"type\":\"mousePressed\",\"x\":" + point + ",\"button\":\"left\",\"clickCount\":1}", cancellationToken).ConfigureAwait(false);
            await CommandAsync("Input.dispatchMouseEvent", sessionId, "{\"type\":\"mouseReleased\",\"x\":" + point + ",\"button\":\"left\",\"clickCount\":1}", cancellationToken).ConfigureAwait(false);
        }

        private async Task SelectAllAsync(string sessionId, CancellationToken cancellationToken)
        {
            await KeyAsync(sessionId, "a", "KeyA", 65, 2, null, cancellationToken).ConfigureAwait(false);
        }

        private async Task TypeCharsAsync(string sessionId, string text, CancellationToken cancellationToken)
        {
            var index = 0;
            while (index < text.Length)
            {
                var size = char.IsHighSurrogate(text[index]) && index + 1 < text.Length ? 2 : 1;
                var character = text.Substring(index, size);
                index += size;
                string key;
                string code;
                int vk;
                int modifiers;
                KeyParts(character, out key, out code, out vk, out modifiers);
                if (vk == 0)
                {
                    await CommandAsync("Input.insertText", sessionId, "{\"text\":" + JsonString(character) + "}", cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await KeyAsync(sessionId, key, code, vk, modifiers, character, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private async Task KeyAsync(string sessionId, string key, string code, int vk, int modifiers, string text, CancellationToken cancellationToken)
        {
            var shared = "\"key\":" + JsonString(key) + ",\"code\":" + JsonString(code) + ",\"windowsVirtualKeyCode\":" + vk.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"nativeVirtualKeyCode\":" + vk.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (modifiers != 0)
            {
                shared += ",\"modifiers\":" + modifiers.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            var down = "{\"type\":\"keyDown\"," + shared;
            if (!string.IsNullOrEmpty(text))
            {
                down += ",\"text\":" + JsonString(text);
            }

            down += "}";
            await CommandAsync("Input.dispatchKeyEvent", sessionId, down, cancellationToken).ConfigureAwait(false);
            await CommandAsync("Input.dispatchKeyEvent", sessionId, "{\"type\":\"keyUp\"," + shared + "}", cancellationToken).ConfigureAwait(false);
        }

        private static void KeyParts(string character, out string key, out string code, out int vk, out int modifiers)
        {
            modifiers = 0;
            key = character ?? string.Empty;
            code = string.Empty;
            vk = 0;
            if (character == null || character.Length != 1)
            {
                return;
            }

            var symbol = character[0];
            if (symbol >= '0' && symbol <= '9')
            {
                code = "Digit" + character;
                vk = symbol;
                return;
            }

            if (symbol >= 'a' && symbol <= 'z')
            {
                code = "Key" + char.ToUpperInvariant(symbol);
                vk = char.ToUpperInvariant(symbol);
                return;
            }

            if (symbol >= 'A' && symbol <= 'Z')
            {
                code = "Key" + character;
                vk = symbol;
                modifiers = 8;
                return;
            }

            if (symbol == ' ')
            {
                key = " ";
                code = "Space";
                vk = 32;
            }
        }

        private static bool TryCenter(string resultJson, out double x, out double y)
        {
            x = 0;
            y = 0;
            if (string.IsNullOrWhiteSpace(resultJson))
            {
                return false;
            }

            try
            {
                var model = JObject.Parse(resultJson)["model"] as JObject;
                var quad = model?["content"] as JArray ?? model?["border"] as JArray;
                if (quad == null || quad.Count < 8)
                {
                    return false;
                }

                double sx = 0;
                double sy = 0;
                for (var i = 0; i < 8; i += 2)
                {
                    sx += (double)quad[i];
                    sy += (double)quad[i + 1];
                }

                x = sx / 4;
                y = sy / 4;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string ObjectId(string resultJson)
        {
            if (string.IsNullOrWhiteSpace(resultJson))
            {
                return string.Empty;
            }

            try
            {
                return (string)JObject.Parse(resultJson)["object"]?["objectId"] ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private struct FieldInfo
        {
            public bool Inspected;
            public bool Editable;
            public string Type;
            public string Autocomplete;
            public string Value;

            public static FieldInfo Missing => new FieldInfo { Type = string.Empty, Autocomplete = string.Empty, Value = string.Empty };

            public static FieldInfo Read(string resultJson)
            {
                try
                {
                    var value = JObject.Parse(resultJson)["result"]?["value"] as JObject;
                    if (value == null)
                    {
                        return Missing;
                    }

                    return new FieldInfo
                    {
                        Inspected = true,
                        Editable = value["editable"] != null && value["editable"].Type == JTokenType.Boolean && (bool)value["editable"],
                        Type = (string)value["type"] ?? string.Empty,
                        Autocomplete = (string)value["autocomplete"] ?? string.Empty,
                        Value = (string)value["value"] ?? string.Empty,
                    };
                }
                catch (Exception)
                {
                    return Missing;
                }
            }
        }

        private async Task<CdpReply> CommandAsync(string method, string sessionId, string paramsJson, CancellationToken cancellationToken)
        {
            CdpSession session;
            lock (_state)
            {
                session = _session;
            }

            if (session == null)
            {
                return CdpReply.Failure(BrowserProbeCode.Closed);
            }

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    return await session.CallAsync(method, sessionId, paramsJson, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested || Volatile.Read(ref _closed) == 1)
                    {
                        throw;
                    }

                    return CdpReply.Failure(BrowserProbeCode.Closed);
                }
            }
        }

        private static string Field(string resultJson, string name)
        {
            if (string.IsNullOrWhiteSpace(resultJson))
            {
                return string.Empty;
            }

            try
            {
                return (string)JObject.Parse(resultJson)[name] ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string Nested(string resultJson, string outer, string inner)
        {
            if (string.IsNullOrWhiteSpace(resultJson))
            {
                return string.Empty;
            }

            try
            {
                return (string)JObject.Parse(resultJson)[outer]?[inner] ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string JsonString(string value)
        {
            return "\"" + (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
        }

        private void StopProcess()
        {
            DropSocket();
            BrowserProcess process;
            lock (_state)
            {
                process = _process;
                _process = null;
                _endpoint = null;
                _tabs.Clear();
            }

            process?.Kill();
        }

        private sealed class AgentTab
        {
            public string TargetId = string.Empty;
            public string SessionId = string.Empty;
            public string Url = string.Empty;
            public int Snapshot;
            public readonly Dictionary<string, AxBinding> Refs = new Dictionary<string, AxBinding>(StringComparer.Ordinal);
        }

        private void ThrowIfClosed()
        {
            if (Volatile.Read(ref _closed) == 1)
            {
                throw new OperationCanceledException();
            }
        }

        /// <summary>Created only while a supported browser is connecting. There is no static WebSocket field.</summary>
        private sealed class WebSocketCdpTransport : ICdpTransport
        {
            private ClientWebSocket _socket;

            public async Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken)
            {
                var socket = new ClientWebSocket();
                try
                {
                    socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                    await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
                    _socket = socket;
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }

            public Task SendAsync(string json, CancellationToken cancellationToken)
            {
                var bytes = Encoding.UTF8.GetBytes(json ?? string.Empty);
                return _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellationToken);
            }

            public async Task<string> ReceiveAsync(CancellationToken cancellationToken)
            {
                var buffer = new byte[8192];
                var builder = new StringBuilder();
                while (true)
                {
                    var result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return null;
                    }

                    builder.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                    if (result.EndOfMessage)
                    {
                        return builder.ToString();
                    }
                }
            }

            public void Dispose()
            {
                var socket = _socket;
                _socket = null;
                if (socket == null)
                {
                    return;
                }

                try
                {
                    if (socket.State == WebSocketState.Open)
                    {
                        socket.Abort();
                    }
                }
                catch (Exception)
                {
                }

                socket.Dispose();
            }
        }
    }

    internal sealed class BrowserProcess
    {
        private readonly object _gate = new object();
        private IntPtr _job;
        private IntPtr _process;
        private readonly int _pid;
        private readonly bool _assigned;
        private bool _killed;

        private BrowserProcess(IntPtr job, IntPtr process, int pid, bool assigned)
        {
            _job = job;
            _process = process;
            _pid = pid;
            _assigned = assigned;
        }

        public bool HasExited
        {
            get
            {
                var handle = _process;
                return handle == IntPtr.Zero || WaitForSingleObject(handle, 0) == 0;
            }
        }

        public static BrowserProcess Start(string executable, string arguments, string workingDirectory)
        {
            var job = CreateJob();
            var command = BrowserLaunch.Quote(executable) + " " + arguments;
            var commandLine = new StringBuilder(command, command.Length + 16);
            var startup = new StartupInfo { cb = Marshal.SizeOf(typeof(StartupInfo)) };
            if (!CreateProcess(executable, commandLine, IntPtr.Zero, IntPtr.Zero, false, CreateSuspended, IntPtr.Zero, workingDirectory, ref startup, out var info))
            {
                CloseHandle(job);
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            try
            {
                var assigned = AssignProcessToJobObject(job, info.hProcess);
                if (ResumeThread(info.hThread) == 0xFFFFFFFF)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                CloseHandle(info.hThread);
                return new BrowserProcess(job, info.hProcess, info.dwProcessId, assigned);
            }
            catch
            {
                TerminateProcess(info.hProcess, 1);
                CloseHandle(info.hThread);
                CloseHandle(info.hProcess);
                CloseHandle(job);
                throw;
            }
        }

        public void Kill()
        {
            lock (_gate)
            {
                if (_killed)
                {
                    return;
                }

                _killed = true;
                if (_job != IntPtr.Zero && _assigned)
                {
                    TerminateJobObject(_job, 1);
                }
                else if (_process != IntPtr.Zero)
                {
                    foreach (var pid in Descendants((uint)_pid))
                    {
                        var handle = OpenProcess(ProcessTerminate, false, pid);
                        if (handle == IntPtr.Zero)
                        {
                            continue;
                        }

                        TerminateProcess(handle, 1);
                        CloseHandle(handle);
                    }

                    TerminateProcess(_process, 1);
                }

                if (_process != IntPtr.Zero)
                {
                    WaitForSingleObject(_process, 2000);
                }

                if (_process != IntPtr.Zero)
                {
                    CloseHandle(_process);
                    _process = IntPtr.Zero;
                }

                if (_job != IntPtr.Zero)
                {
                    CloseHandle(_job);
                    _job = IntPtr.Zero;
                }
            }
        }

        private static IntPtr CreateJob()
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            var info = new JobObjectExtendedLimitInformation();
            info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
            var length = Marshal.SizeOf(typeof(JobObjectExtendedLimitInformation));
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, ref info, (uint)length))
            {
                var error = Marshal.GetLastWin32Error();
                CloseHandle(job);
                throw new Win32Exception(error);
            }

            return job;
        }

        private static List<uint> Descendants(uint rootPid)
        {
            var children = new Dictionary<uint, List<uint>>();
            var snapshot = CreateToolhelp32Snapshot(Th32CsSnapProcess, 0);
            if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
            {
                return new List<uint>();
            }

            try
            {
                var entry = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf(typeof(ProcessEntry32)) };
                if (!Process32FirstW(snapshot, ref entry))
                {
                    return new List<uint>();
                }

                do
                {
                    if (!children.TryGetValue(entry.th32ParentProcessID, out var kids))
                    {
                        kids = new List<uint>();
                        children[entry.th32ParentProcessID] = kids;
                    }

                    kids.Add(entry.th32ProcessID);
                    entry.dwSize = (uint)Marshal.SizeOf(typeof(ProcessEntry32));
                }
                while (Process32NextW(snapshot, ref entry));
            }
            finally
            {
                CloseHandle(snapshot);
            }

            var ordered = new List<uint>();
            var seen = new HashSet<uint>();
            var stack = new Stack<uint>();
            if (children.TryGetValue(rootPid, out var roots))
            {
                for (var i = 0; i < roots.Count; i++)
                {
                    stack.Push(roots[i]);
                }
            }

            while (stack.Count > 0)
            {
                var pid = stack.Pop();
                if (!seen.Add(pid) || pid == rootPid)
                {
                    continue;
                }

                ordered.Add(pid);
                if (children.TryGetValue(pid, out var kids))
                {
                    for (var i = 0; i < kids.Count; i++)
                    {
                        stack.Push(kids[i]);
                    }
                }
            }

            ordered.Reverse();
            return ordered;
        }

        private const uint CreateSuspended = 0x00000004;
        private const uint WaitObject0 = 0;
        private const uint Th32CsSnapProcess = 0x00000002;
        private const uint ProcessTerminate = 0x0001;
        private const int JobObjectExtendedLimitInformationClass = 9;
        private const uint JobObjectLimitKillOnJobClose = 0x2000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectBasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectExtendedLimitInformation
        {
            public JobObjectBasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcess(
            string applicationName,
            StringBuilder commandLine,
            IntPtr processAttributes,
            IntPtr threadAttributes,
            bool inheritHandles,
            uint creationFlags,
            IntPtr environment,
            string currentDirectory,
            ref StartupInfo startupInfo,
            out ProcessInformation processInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(IntPtr thread);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JobObjectExtendedLimitInformation info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(IntPtr job, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr process, uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);
    }
}
