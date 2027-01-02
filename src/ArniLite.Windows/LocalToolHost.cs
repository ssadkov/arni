using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArniLite.Core;
using ArniLite.Storage;
using Newtonsoft.Json.Linq;

namespace ArniLite.Windows
{
    public sealed class LocalToolHost : IToolExecutor
    {
        private readonly WorkspaceService _workspace;
        private readonly IProcessRunner _processes;
        private readonly ISideEffectJournal _journal;
        private readonly IUserApproval _approval;
        private readonly ArniLite.Api.ArniApiClient _api;
        private readonly Func<string> _token;
        private readonly Func<IBrowserPages> _browser;
        private readonly SnapshotStall _stall = new SnapshotStall();
        private string _browserTurn = string.Empty;
        private readonly System.Collections.Generic.HashSet<string> _browserOrigins = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private ArniLite.Api.McpBundle _remote;
        private static readonly ArniLite.Api.WebPageClient SharedPages = new ArniLite.Api.WebPageClient();
        private readonly ArniLite.Api.WebPageClient _pages;

        public LocalToolHost(WorkspaceService workspace, IProcessRunner processes, ISideEffectJournal journal, IUserApproval approval, ArniLite.Api.ArniApiClient api, Func<string> token, ArniLite.Api.WebPageClient? pages = null, Func<IBrowserPages> browser = null)
        {
            _workspace = workspace;
            _processes = processes;
            _journal = journal;
            _approval = approval;
            _api = api;
            _token = token ?? (() => string.Empty);
            _pages = pages ?? SharedPages;
            _browser = browser;
        }

        public void UseRemote(ArniLite.Api.McpBundle session)
        {
            _remote = session;
        }

        public async Task<ToolExecution> ExecuteAsync(string turnId, int round, ToolCallRecord call, CancellationToken cancellationToken)
        {
            try
            {
                var args = JObject.Parse(call.ArgumentsJson);
                switch (call.Name)
                {
                    case "list_files":
                        return Done(List(args));
                    case "read_file":
                        return Done(Read(args));
                    case "read_pdf":
                        return Done(ReadPdf(args));
                    case "search_text":
                        return Done(Search(args));
                    case "read_skill":
                        return ReadSkill(args);
                    case "web_search":
                        return await WebSearchAsync(args, cancellationToken).ConfigureAwait(false);
                    case "read_page":
                        return await ReadPageAsync(args, cancellationToken).ConfigureAwait(false);
                    case "propose_file_change":
                        return await ChangeAsync(turnId, round, call, args, cancellationToken).ConfigureAwait(false);
                    case "generate_image":
                        return await ImageAsync(turnId, round, call, args, cancellationToken).ConfigureAwait(false);
                    case "run_command":
                        return await CommandAsync(turnId, round, call, args, cancellationToken).ConfigureAwait(false);
                    case "browser_open":
                        return await BrowserOpenAsync(turnId, round, call, args, cancellationToken).ConfigureAwait(false);
                    case "browser_read":
                        return await BrowserReadAsync(turnId, round, call, args, cancellationToken).ConfigureAwait(false);
                    case "browser_click":
                        return await BrowserClickAsync(turnId, round, call, args, cancellationToken).ConfigureAwait(false);
                    case "browser_type":
                        return await BrowserTypeAsync(turnId, round, call, args, cancellationToken).ConfigureAwait(false);
                    default:
                        if (_remote != null && _remote.Owns(call.Name))
                        {
                            return await RemoteAsync(turnId, round, call, cancellationToken).ConfigureAwait(false);
                        }

                        return Fail("failed", "Unknown tool.", false);
                }
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                return Fail("failed", ex.Message, false);
            }
        }

        private string List(JObject args)
        {
            var entries = _workspace.List((string)args["path"] ?? string.Empty, (int?)args["depth"] ?? 1, (int?)args["limit"] ?? 50);
            var array = new JArray();
            for (var i = 0; i < entries.Count; i++)
            {
                array.Add(entries[i]);
            }
            return new JObject
            {
                ["schema_version"] = 1,
                ["status"] = "completed",
                ["result"] = new JObject { ["entries"] = array },
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        private string Read(JObject args)
        {
            var slice = _workspace.Read((string)args["path"] ?? string.Empty, (int?)args["start_line"] ?? 1, (int?)args["max_lines"] ?? WorkspaceService.MaxReadLines);
            return new JObject
            {
                ["schema_version"] = 1,
                ["status"] = "completed",
                ["result"] = new JObject
                {
                    ["path"] = slice.Path,
                    ["text"] = slice.Text,
                    ["encoding"] = slice.Encoding,
                    ["newline"] = slice.Newline,
                    ["hash"] = slice.Hash,
                    ["start_line"] = slice.StartLine,
                    ["line_count"] = slice.LineCount,
                    ["truncated"] = slice.Truncated,
                },
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        private string ReadPdf(JObject args)
        {
            var slice = _workspace.ReadPdf((string)args["path"] ?? string.Empty, (int?)args["start_page"] ?? 1, (int?)args["max_pages"] ?? WorkspaceService.MaxPdfPages);
            var pages = new JArray();
            var empty = 0;
            foreach (var page in slice.Pages)
            {
                if (page.Text.Length == 0)
                {
                    empty++;
                }

                pages.Add(new JObject { ["page"] = page.Page, ["text"] = page.Text });
            }

            var result = new JObject
            {
                ["path"] = slice.Path,
                ["page_count"] = slice.PageCount,
                ["pages"] = pages,
            };
            if (slice.NextPage > 0)
            {
                result["next_page"] = slice.NextPage;
            }

            if (slice.PageTruncated)
            {
                result["page_truncated"] = true;
            }

            if (empty > 0)
            {
                result["pages_without_text"] = empty;
            }

            return new JObject
            {
                ["schema_version"] = 1,
                ["status"] = "completed",
                ["result"] = result,
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        private async Task<ToolExecution> WebSearchAsync(JObject args, CancellationToken cancellationToken)
        {
            var query = ((string)args["query"] ?? string.Empty).Trim();
            if (query.Length == 0)
            {
                return Fail("failed", "Provide a search query.", false);
            }

            if (query.Length > 300)
            {
                query = query.Substring(0, 300);
            }

            var token = _token();
            if (string.IsNullOrEmpty(token))
            {
                return Fail("failed", "Sign in to Arni to search the web.", false);
            }

            try
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    limit.CancelAfter(TimeSpan.FromSeconds(20));
                    var results = await _api.SearchWebAsync(token, query, limit.Token).ConfigureAwait(false);
                    var json = new JObject
                    {
                        ["schema_version"] = 1,
                        ["status"] = "completed",
                        ["result"] = new JObject { ["results"] = results },
                    }.ToString(Newtonsoft.Json.Formatting.None);
                    return Done(json);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Fail("failed", "Web search timed out.", false);
            }
        }

        private async Task<ToolExecution> ReadPageAsync(JObject args, CancellationToken cancellationToken)
        {
            try
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    limit.CancelAfter(TimeSpan.FromSeconds(30));
                    var page = await _pages.ReadAsync((string)args["url"] ?? string.Empty, limit.Token).ConfigureAwait(false);
                    return Done(new JObject
                    {
                        ["schema_version"] = 1,
                        ["status"] = "completed",
                        ["result"] = new JObject
                        {
                            ["url"] = page.Url,
                            ["title"] = page.Title,
                            ["text"] = page.Text,
                            ["truncated"] = page.Truncated,
                        },
                    }.ToString(Newtonsoft.Json.Formatting.None));
                }
            }
            catch (ArniLite.Api.WebPageException ex)
            {
                return Fail("failed", ex.Message, false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Fail("failed", "The page took too long to load.", false);
            }
            catch (System.Net.Http.HttpRequestException)
            {
                return Fail("failed", "The page could not be loaded.", false);
            }
        }

        private ToolExecution ReadSkill(JObject args)
        {
            var name = ((string)args["name"] ?? string.Empty).Trim();
            var text = SkillCatalog.Read(_workspace.Root, name);
            if (text.Length == 0)
            {
                return Fail("failed", "Unknown skill.", false);
            }

            return Done(new JObject
            {
                ["schema_version"] = 1,
                ["status"] = "completed",
                ["result"] = new JObject { ["name"] = name, ["text"] = text },
            }.ToString(Newtonsoft.Json.Formatting.None));
        }

        private async Task<ToolExecution> RemoteAsync(string turnId, int round, ToolCallRecord call, CancellationToken cancellationToken)
        {
            var key = HistoryKey.ToolKey(turnId, round, call.Id);
            var hash = HistoryKey.ArgumentsHash(call.ArgumentsJson);
            if (!SideEffectGuard.TryPrepare(_journal, key, hash, out var blockedStatus, out var blockedJson))
            {
                return new ToolExecution { Status = blockedStatus, ContentJson = blockedJson, SideEffect = true };
            }

            var preview = call.ArgumentsJson ?? string.Empty;
            if (preview.Length > 400)
            {
                preview = preview.Substring(0, 400);
            }

            var allowed = _approval.AllowSideEffectsForSession
                || await _approval.ApproveAsync("Вызвать " + call.Name, preview, cancellationToken).ConfigureAwait(false);
            if (!allowed)
            {
                var denied = SideEffectGuard.Result("denied", "The user denied the MCP tool.");
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "denied", ResultJson = denied });
                return new ToolExecution { Status = "denied", ContentJson = denied, SideEffect = true };
            }

            cancellationToken.ThrowIfCancellationRequested();
            _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "executing" });
            try
            {
                var called = await _remote.CallAsync(call.Name, call.ArgumentsJson, cancellationToken).ConfigureAwait(false);
                var status = called.IsError ? "failed" : "completed";
                var json = new JObject
                {
                    ["schema_version"] = 1,
                    ["tool_call_id"] = call.Id,
                    ["status"] = status,
                    ["result"] = new JObject { ["text"] = called.Text },
                }.ToString(Newtonsoft.Json.Formatting.None);
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = status, ResultJson = json });
                return new ToolExecution { Status = status, ContentJson = json, SideEffect = true };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                var failed = SideEffectGuard.Result("failed", ex.Message);
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = failed });
                return new ToolExecution { Status = "failed", ContentJson = failed, SideEffect = true };
            }
        }

        private string Search(JObject args)
        {
            var matches = _workspace.Search((string)args["query"] ?? string.Empty, (string)args["path"] ?? string.Empty, (int?)args["limit"] ?? 20);
            var array = new JArray();
            for (var i = 0; i < matches.Count; i++)
            {
                array.Add(matches[i]);
            }
            return new JObject
            {
                ["schema_version"] = 1,
                ["status"] = "completed",
                ["result"] = new JObject { ["matches"] = array },
            }.ToString(Newtonsoft.Json.Formatting.None);
        }

        private async Task<ToolExecution> ChangeAsync(string turnId, int round, ToolCallRecord call, JObject args, CancellationToken cancellationToken)
        {
            var proposal = _workspace.Propose(
                (string)args["path"] ?? string.Empty,
                (string)args["expected_hash"] ?? string.Empty,
                (bool?)args["must_not_exist"] ?? false,
                (string)args["content"] ?? string.Empty);
            var key = HistoryKey.ToolKey(turnId, round, call.Id);
            var hash = HistoryKey.ArgumentsHash(call.ArgumentsJson);
            if (!SideEffectGuard.TryPrepare(_journal, key, hash, out var blockedStatus, out var blockedJson))
            {
                return new ToolExecution { Status = blockedStatus, ContentJson = blockedJson, SideEffect = true };
            }

            var allowed = _approval.AllowSideEffectsForSession
                || await _approval.ApproveAsync("Записать " + proposal.RelativePath, proposal.Preview, cancellationToken).ConfigureAwait(false);
            if (!allowed)
            {
                var denied = SideEffectGuard.Result("denied", "The user denied the file change.");
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "denied", ResultJson = denied });
                return new ToolExecution { Status = "denied", ContentJson = denied, SideEffect = true };
            }

            _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "executing" });
            try
            {
                var newHash = _workspace.Apply(proposal);
                var json = new JObject
                {
                    ["schema_version"] = 1,
                    ["status"] = "completed",
                    ["result"] = new JObject { ["path"] = proposal.RelativePath, ["hash"] = newHash },
                }.ToString(Newtonsoft.Json.Formatting.None);
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "completed", ResultJson = json });
                return new ToolExecution { Status = "completed", ContentJson = json, SideEffect = true };
            }
            catch (Exception ex)
            {
                var failed = SideEffectGuard.Result("failed", ex.Message);
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = failed });
                return new ToolExecution { Status = "failed", ContentJson = failed, SideEffect = true };
            }
        }

        private async Task<ToolExecution> ImageAsync(string turnId, int round, ToolCallRecord call, JObject args, CancellationToken cancellationToken)
        {
            var prompt = ((string)args["prompt"] ?? string.Empty).Trim();
            var savePath = (string)args["save_path"] ?? string.Empty;
            var ratio = ImageAsset.NormalizeRatio((string)args["aspect_ratio"]);
            if (prompt.Length == 0 || prompt.Length > ImageAsset.MaxPromptLength)
            {
                return Fail("failed", "Provide an image description of up to 10,000 characters.", true);
            }

            if (ImageAsset.HasUnsupportedScript(prompt))
            {
                return Fail("failed", "Write the image description in English. Cyrillic text is rejected by the image model.", true);
            }

            if (ratio == null)
            {
                return Fail("failed", "Choose one of the supported aspect ratios.", true);
            }

            if (string.IsNullOrEmpty(_workspace.Root))
            {
                return Fail("failed", "Open one local project folder to save generated images.", true);
            }

            string full;
            try
            {
                full = _workspace.NewPngPath(savePath);
            }
            catch (Exception ex)
            {
                return Fail("failed", ex.Message, true);
            }

            var token = _token();
            if (string.IsNullOrEmpty(token))
            {
                return Fail("failed", "Sign in to Arni to generate images.", true);
            }

            var key = HistoryKey.ToolKey(turnId, round, call.Id);
            var hash = HistoryKey.ArgumentsHash(call.ArgumentsJson);
            if (!SideEffectGuard.TryPrepare(_journal, key, hash, out var blockedStatus, out var blockedJson))
            {
                return new ToolExecution { Status = blockedStatus, ContentJson = blockedJson, SideEffect = true };
            }

            var allowed = _approval.AllowSideEffectsForSession
                || await _approval.ApproveAsync("Сгенерировать картинку", "Stable Image Core, $0.04\n" + savePath + "\n" + prompt, cancellationToken).ConfigureAwait(false);
            if (!allowed)
            {
                var denied = SideEffectGuard.Result("denied", "The user denied image generation.");
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "denied", ResultJson = denied });
                return new ToolExecution { Status = "denied", ContentJson = denied, SideEffect = true };
            }

            cancellationToken.ThrowIfCancellationRequested();
            _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "executing" });
            try
            {
                ArniLite.Api.GeneratedImage image;
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(240)))
                {
                    image = await _api.GenerateImageAsync(token, prompt, ratio, ImageAsset.RequestKey(_workspace.Root, savePath, prompt, ratio), limit.Token).ConfigureAwait(false);
                }
                full = _workspace.NewPngPath(savePath);
                var directory = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                using (var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(image.Png, 0, image.Png.Length);
                }

                var json = new JObject
                {
                    ["schema_version"] = 1,
                    ["status"] = "completed",
                    ["result"] = new JObject
                    {
                        ["path"] = full,
                        ["model"] = image.Model,
                        ["cost_micros"] = image.CostMicros,
                    },
                }.ToString(Newtonsoft.Json.Formatting.None);
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "completed", ResultJson = json });
                return new ToolExecution { Status = "completed", ContentJson = json, SideEffect = true };
            }
            catch (OperationCanceledException)
            {
                var timedOut = SideEffectGuard.Result("failed", "Image generation timed out. Retry with the same description and path to recover it without a second charge.");
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = timedOut });
                return new ToolExecution { Status = "failed", ContentJson = timedOut, SideEffect = true };
            }
            catch (Exception ex)
            {
                var failed = SideEffectGuard.Result("failed", ex.Message);
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = failed });
                return new ToolExecution { Status = "failed", ContentJson = failed, SideEffect = true };
            }
        }

        private async Task<ToolExecution> CommandAsync(string turnId, int round, ToolCallRecord call, JObject args, CancellationToken cancellationToken)
        {
            var shell = ((string)args["shell"] ?? string.Empty).ToLowerInvariant();
            var command = (string)args["command"] ?? string.Empty;
            if (command.Length == 0 || (shell != "powershell" && shell != "cmd"))
            {
                return Fail("failed", "shell must be powershell or cmd, and command must not be empty.", true);
            }

            string cwd;
            if (string.IsNullOrEmpty(_workspace.Root))
            {
                cwd = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            else if (!WorkspacePath.TryCombine(_workspace.Root, (string)args["cwd"] ?? string.Empty, out cwd, out var error))
            {
                return Fail("failed", error, true);
            }

            var timeout = (int?)args["timeout_ms"] ?? 300000;
            if (timeout < 1000)
            {
                timeout = 1000;
            }

            if (timeout > 600000)
            {
                timeout = 600000;
            }

            var key = HistoryKey.ToolKey(turnId, round, call.Id);
            var hash = HistoryKey.ArgumentsHash(call.ArgumentsJson);
            if (!SideEffectGuard.TryPrepare(_journal, key, hash, out var blockedStatus, out var blockedJson))
            {
                return new ToolExecution { Status = blockedStatus, ContentJson = blockedJson, SideEffect = true };
            }

            var body = shell + " in " + cwd + Environment.NewLine + command
                + Environment.NewLine + "The command runs as the current user, not inside a sandbox.";
            var allowed = _approval.AllowSideEffectsForSession
                || await _approval.ApproveAsync("Запустить команду", body, cancellationToken).ConfigureAwait(false);
            if (!allowed)
            {
                var denied = SideEffectGuard.Result("denied", "The user denied the command.");
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "denied", ResultJson = denied });
                return new ToolExecution { Status = "denied", ContentJson = denied, SideEffect = true };
            }

            _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "executing" });
            ProcessRunResult ran;
            if (shell == "powershell")
            {
                ran = await _processes.RunProcessAsync(
                    Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                    "-NoLogo -NoProfile -NonInteractive -Command -",
                    command,
                    cwd,
                    timeout,
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var script = Path.Combine(Path.GetTempPath(), "arni-lite-" + Guid.NewGuid().ToString("N") + ".cmd");
                File.WriteAllText(script, CmdScript.Text(command), CmdScript.Encoding);
                try
                {
                    ran = await _processes.RunProcessAsync(
                        Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                        "/D /C \"" + script + "\"",
                        null,
                        cwd,
                        timeout,
                        cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    if (File.Exists(script))
                    {
                        File.Delete(script);
                    }
                }
            }

            var status = ran.Status == "completed" ? "completed" : ran.Status;
            var json = new JObject
            {
                ["schema_version"] = 1,
                ["tool_call_id"] = call.Id,
                ["status"] = status,
                ["result"] = new JObject
                {
                    ["exit_code"] = ran.ExitCode,
                    ["stdout"] = ran.Stdout,
                    ["stderr"] = ran.Stderr,
                    ["duration_ms"] = ran.DurationMs,
                    ["truncated"] = ran.Truncated,
                    ["job_assigned"] = ran.JobAssigned,
                    ["survivors"] = new JArray(ran.Survivors),
                },
            }.ToString(Newtonsoft.Json.Formatting.None);
            _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = status, ResultJson = json });
            return new ToolExecution { Status = status, ContentJson = json, SideEffect = true };
        }

        /// <summary>One confirmation covers one site in one turn: a page cannot lead the agent on to another site unasked.</summary>
        private bool BrowserConfirmed(string turnId, string url)
        {
            return _browserTurn == turnId && _browserOrigins.Contains(BrowserAddress.Origin(url));
        }

        private void ConfirmBrowser(string turnId, string url)
        {
            if (_browserTurn != turnId)
            {
                _browserTurn = turnId;
                _browserOrigins.Clear();
            }

            _browserOrigins.Add(BrowserAddress.Origin(url));
        }

        /// <summary>A public page may redirect to the router or a local service. Its text stays out of the chat until that address is confirmed.</summary>
        private bool LedToLocalNetwork(string turnId, string url)
        {
            return BrowserAddress.IsLocal(url) && !BrowserConfirmed(turnId, url);
        }

        private async Task<ToolExecution> BrowserOpenAsync(string turnId, int round, ToolCallRecord call, JObject args, CancellationToken cancellationToken)
        {
            var pages = _browser == null ? null : _browser();
            if (pages == null)
            {
                return Fail("failed", "The agent browser is off.", false);
            }

            var uri = BrowserAddress.Check((string)args["url"], out var reason);
            if (uri == null)
            {
                return Fail("failed", reason, false);
            }

            var logged = BrowserAddress.ForLog(uri);
            var key = HistoryKey.ToolKey(turnId, round, call.Id);
            var hash = HistoryKey.ArgumentsHash(call.ArgumentsJson);
            if (!SideEffectGuard.TryPrepare(_journal, key, hash, out var blockedStatus, out var blockedJson))
            {
                return new ToolExecution { Status = blockedStatus, ContentJson = blockedJson, SideEffect = true };
            }

            if (!BrowserConfirmed(turnId, uri.AbsoluteUri))
            {
                var allowed = await _approval.ApproveAsync(StringCatalog.Get("BrowserOpenTitle"), logged, cancellationToken).ConfigureAwait(false);
                if (!allowed)
                {
                    var denied = SideEffectGuard.Result("denied", "The user denied opening the page.");
                    _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "denied", ResultJson = denied });
                    return new ToolExecution { Status = "denied", ContentJson = denied, SideEffect = true };
                }

                ConfirmBrowser(turnId, uri.AbsoluteUri);
            }

            _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "executing" });
            BrowserPage page;
            try
            {
                page = await pages.OpenAsync(uri.AbsoluteUri, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                var failed = SideEffectGuard.Result("failed", "The browser could not open the page.");
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = failed });
                DiagnosticLog.Current.Write("agent_browser_failed", phase: "open", exception: ex);
                return new ToolExecution { Status = "failed", ContentJson = failed, SideEffect = true };
            }

            if (!page.Ok)
            {
                var failed = SideEffectGuard.Result("failed", BrowserMessage(page.Error));
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = failed });
                return new ToolExecution { Status = "failed", ContentJson = failed, SideEffect = true };
            }

            _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "completed", ResultJson = BrowserJournal.Entry("browser_open", page.Url) });
            return PageResult(turnId, page, _stall.Observe(turnId, page.Tab, page.Tree));
        }

        private async Task<ToolExecution> BrowserReadAsync(string turnId, int round, ToolCallRecord call, JObject args, CancellationToken cancellationToken)
        {
            var pages = _browser == null ? null : _browser();
            if (pages == null)
            {
                return Fail("failed", "The agent browser is off.", false);
            }

            var tab = ((string)args["tab"] ?? string.Empty).Trim();
            if (tab.Length == 0)
            {
                return Fail("failed", "Give the tab id from browser_open.", false);
            }

            BrowserPage page;
            try
            {
                page = await pages.ReadAsync(tab, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Current.Write("agent_browser_failed", phase: "read", exception: ex);
                return Fail("failed", "The browser connection closed.", false);
            }

            if (!page.Ok)
            {
                return Fail("failed", BrowserMessage(page.Error), false);
            }

            var key = HistoryKey.ToolKey(turnId, round, call.Id);
            _journal.Append(new SideEffectEntry
            {
                Key = key,
                ArgumentsHash = HistoryKey.ArgumentsHash(call.ArgumentsJson),
                State = "completed",
                ResultJson = BrowserJournal.Entry("browser_read", page.Url),
            });
            return PageResult(turnId, page, _stall.Observe(turnId, page.Tab, page.Tree));
        }

        private async Task<ToolExecution> BrowserClickAsync(string turnId, int round, ToolCallRecord call, JObject args, CancellationToken cancellationToken)
        {
            var pages = _browser == null ? null : _browser();
            if (pages == null)
            {
                return Fail("failed", "The agent browser is off.", false);
            }

            if (!BrowserRef(args, out var tab, out var snapshot, out var reference, out var problem))
            {
                return Fail("failed", problem, false);
            }

            var target = await DescribeAsync(pages, tab, snapshot, reference, cancellationToken).ConfigureAwait(false);
            if (!target.Ok)
            {
                return Fail("failed", BrowserMessage(target.Error), false);
            }

            var key = HistoryKey.ToolKey(turnId, round, call.Id);
            var hash = HistoryKey.ArgumentsHash(call.ArgumentsJson);
            if (!SideEffectGuard.TryPrepare(_journal, key, hash, out var blockedStatus, out var blockedJson))
            {
                return new ToolExecution { Status = blockedStatus, ContentJson = blockedJson, SideEffect = true };
            }

            // A click that can submit or navigate always asks. Session trust does not skip it.
            if (BrowserAction.NeedsPrompt(false, target.Role, target.Expanded, BrowserConfirmed(turnId, target.Url)))
            {
                var allowed = await _approval.ApproveAsync(StringCatalog.Get("BrowserClickTitle"), ClickBody(target), cancellationToken).ConfigureAwait(false);
                if (!allowed)
                {
                    var denied = SideEffectGuard.Result("denied", "The user denied the click.");
                    _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "denied", ResultJson = denied });
                    return new ToolExecution { Status = "denied", ContentJson = denied, SideEffect = true };
                }

                ConfirmBrowser(turnId, target.Url);
            }

            BrowserPage page;
            try
            {
                page = await pages.ClickAsync(tab, snapshot, reference, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Current.Write("agent_browser_failed", phase: "click", exception: ex);
                var failed = SideEffectGuard.Result("failed", "The browser connection closed.");
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = failed });
                return new ToolExecution { Status = "failed", ContentJson = failed, SideEffect = true };
            }

            if (!page.Ok)
            {
                var failed = SideEffectGuard.Result("failed", BrowserMessage(page.Error));
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = failed });
                return new ToolExecution { Status = "failed", ContentJson = failed, SideEffect = true };
            }

            _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "completed", ResultJson = BrowserJournal.Entry("browser_click", page.Url) });
            _stall.Act(turnId, page.Tab);
            return PageResult(turnId, page, _stall.Observe(turnId, page.Tab, page.Tree));
        }

        private async Task<ToolExecution> BrowserTypeAsync(string turnId, int round, ToolCallRecord call, JObject args, CancellationToken cancellationToken)
        {
            var pages = _browser == null ? null : _browser();
            if (pages == null)
            {
                return Fail("failed", "The agent browser is off.", false);
            }

            if (!BrowserRef(args, out var tab, out var snapshot, out var reference, out var problem))
            {
                return Fail("failed", problem, false);
            }

            var text = (string)args["text"] ?? string.Empty;
            var target = await DescribeAsync(pages, tab, snapshot, reference, cancellationToken).ConfigureAwait(false);
            if (!target.Ok)
            {
                return Fail("failed", BrowserMessage(target.Error), false);
            }

            if (!target.Inspected)
            {
                return Fail("failed", "The field could not be checked.", false);
            }

            if (target.Sensitive)
            {
                return Fail("failed", BrowserAction.SensitiveField, false);
            }

            if (!target.Editable)
            {
                return Fail("failed", "That element is not an editable field.", false);
            }

            var key = HistoryKey.ToolKey(turnId, round, call.Id);
            var hash = HistoryKey.ArgumentsHash(call.ArgumentsJson);
            if (!SideEffectGuard.TryPrepare(_journal, key, hash, out var blockedStatus, out var blockedJson))
            {
                return new ToolExecution { Status = blockedStatus, ContentJson = blockedJson, SideEffect = true };
            }

            if (BrowserAction.NeedsPrompt(true, target.Role, target.Expanded, BrowserConfirmed(turnId, target.Url)))
            {
                var allowed = await _approval.ApproveAsync(StringCatalog.Get("BrowserTypeTitle"), ClickBody(target), cancellationToken).ConfigureAwait(false);
                if (!allowed)
                {
                    var denied = SideEffectGuard.Result("denied", "The user denied typing into the field.");
                    _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "denied", ResultJson = denied });
                    return new ToolExecution { Status = "denied", ContentJson = denied, SideEffect = true };
                }

                ConfirmBrowser(turnId, target.Url);
            }

            BrowserTypeResult typed;
            try
            {
                typed = await pages.TypeAsync(tab, snapshot, reference, text, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DiagnosticLog.Current.Write("agent_browser_failed", phase: "type", exception: ex);
                var failed = SideEffectGuard.Result("failed", "The browser connection closed.");
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = failed });
                return new ToolExecution { Status = "failed", ContentJson = failed, SideEffect = true };
            }

            if (typed.Error == "sensitive")
            {
                var refused = SideEffectGuard.Result("failed", BrowserAction.SensitiveField);
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = refused });
                return new ToolExecution { Status = "failed", ContentJson = refused, SideEffect = true };
            }

            if (!typed.Ok && typed.Error == "mismatch")
            {
                var failedResult = new JObject
                {
                    ["message"] = "The field did not keep the typed text.",
                    ["typed"] = typed.Typed,
                    ["actual"] = typed.Actual,
                };
                if (typed.Page != null && typed.Page.Ok)
                {
                    failedResult["tab"] = typed.Page.Tab;
                    failedResult["snapshot"] = typed.Page.Snapshot;
                    failedResult["url"] = typed.Page.Url;
                    failedResult["tree"] = typed.Page.Tree;
                    _stall.Act(turnId, typed.Page.Tab);
                    _stall.Observe(turnId, typed.Page.Tab, typed.Page.Tree);
                }

                var failed = new JObject
                {
                    ["schema_version"] = 1,
                    ["status"] = "failed",
                    ["result"] = failedResult,
                }.ToString(Newtonsoft.Json.Formatting.None);
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = SideEffectGuard.Result("failed", "The field value did not match.") });
                return new ToolExecution { Status = "failed", ContentJson = failed, SideEffect = true };
            }

            if (!typed.Ok || typed.Page == null || !typed.Page.Ok)
            {
                var failed = SideEffectGuard.Result("failed", BrowserMessage(typed.Error));
                _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "failed", ResultJson = failed });
                return new ToolExecution { Status = "failed", ContentJson = failed, SideEffect = true };
            }

            _journal.Append(new SideEffectEntry { Key = key, ArgumentsHash = hash, State = "completed", ResultJson = BrowserJournal.Entry("browser_type", typed.Page.Url) });
            _stall.Act(turnId, typed.Page.Tab);
            var execution = PageResult(turnId, typed.Page, _stall.Observe(turnId, typed.Page.Tab, typed.Page.Tree));
            var body = JObject.Parse(execution.ContentJson);
            body["result"]["actual"] = typed.Actual;
            execution.ContentJson = body.ToString(Newtonsoft.Json.Formatting.None);
            return execution;
        }

        private static async Task<BrowserTarget> DescribeAsync(IBrowserPages pages, string tab, int snapshot, string reference, CancellationToken cancellationToken)
        {
            try
            {
                return await pages.DescribeAsync(tab, snapshot, reference, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                return BrowserTarget.Fail(BrowserProbeCode.Closed);
            }
        }

        private static bool BrowserRef(JObject args, out string tab, out int snapshot, out string reference, out string problem)
        {
            tab = ((string)args["tab"] ?? string.Empty).Trim();
            reference = ((string)args["ref"] ?? string.Empty).Trim();
            snapshot = (int?)args["snapshot"] ?? 0;
            problem = string.Empty;
            if (tab.Length == 0 || reference.Length == 0 || snapshot < 1)
            {
                problem = "Pass the tab, the latest snapshot number, and a ref from that snapshot.";
                return false;
            }

            return true;
        }

        private static string ClickBody(BrowserTarget target)
        {
            var label = target.Role ?? string.Empty;
            var name = (target.Name ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            if (name.Length > 0)
            {
                label += " \"" + name + "\"";
            }

            return label + "\n" + (target.Url ?? string.Empty);
        }

        private ToolExecution PageResult(string turnId, BrowserPage page, bool stalled)
        {
            if (LedToLocalNetwork(turnId, page.Url))
            {
                return Fail("failed", "The page led to this computer or the local network (" + page.Url + "). Its text is not read. Open that address with browser_open if the person asked for it.", false);
            }

            var result = new JObject
            {
                ["tab"] = page.Tab,
                ["snapshot"] = page.Snapshot,
                ["url"] = page.Url,
                ["truncated"] = page.Truncated,
                ["tree"] = page.Tree,
            };
            if (stalled)
            {
                result["message"] = "The same snapshot was read three times. Stop and answer from this page.";
            }

            var json = new JObject
            {
                ["schema_version"] = 1,
                ["status"] = stalled ? "stopped" : "completed",
                ["result"] = result,
            }.ToString(Newtonsoft.Json.Formatting.None);
            return new ToolExecution { Status = stalled ? "stopped" : "completed", ContentJson = json, SideEffect = false };
        }

        private static string BrowserMessage(string error)
        {
            switch (error)
            {
                case BrowserProbeCode.Missing: return "The agent browser is unavailable.";
                case BrowserProbeCode.Policy: return "Remote debugging is blocked by policy.";
                case BrowserProbeCode.Launch: return "The browser could not be started.";
                case BrowserProbeCode.Port: return "The browser did not open a debugging port.";
                case BrowserProbeCode.Closed: return "The browser connection closed.";
                case "tab": return "That tab is not open. Call browser_open again.";
                case "snapshot": return BrowserAction.StaleRef;
                case "visible": return "That element is not visible. Read the page again.";
                case "editable": return "That element is not an editable field.";
                case "sensitive": return BrowserAction.SensitiveField;
                default: return string.IsNullOrEmpty(error) ? "The browser failed." : error;
            }
        }

        private static ToolExecution Done(string json)
        {
            return new ToolExecution { Status = "completed", ContentJson = json, SideEffect = false };
        }

        private static ToolExecution Fail(string status, string message, bool sideEffect)
        {
            return new ToolExecution
            {
                Status = status,
                SideEffect = sideEffect,
                ContentJson = SideEffectGuard.Result(status, message),
            };
        }
    }
}
