using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ArniLite.Core;
using ArniLite.Storage;
using ArniLite.Windows;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ArniLite.AppTests
{
    public class CommandToolTests
    {
        [Theory]
        [InlineData(null, true, "powershell.exe", "completed")]
        [InlineData("CMD", true, "cmd.exe", "completed")]
        [InlineData("bash", true, null, "failed")]
        [InlineData(null, false, null, "denied")]
        public async Task UsesPowerShellForAnOmittedShellAndStillRequiresApproval(
            string? shell, bool allowed, string? expectedExecutable, string expectedStatus)
        {
            var journalPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jsonl");
            try
            {
                var approval = new CommandApproval(allowed);
                var runner = new CommandRunner();
                var tools = new LocalToolHost(new WorkspaceService(), runner, new JsonlJournal(journalPath), approval, null, null);
                var arguments = new JObject { ["command"] = "echo smoke" };
                if (shell != null)
                {
                    arguments["shell"] = shell;
                }

                var call = new ToolCallRecord { Id = "smoke", Name = "run_command", ArgumentsJson = arguments.ToString() };
                var result = await tools.ExecuteAsync("smoke-turn", 1, call, CancellationToken.None);

                Assert.Equal(expectedStatus, result.Status);
                Assert.Equal(expectedExecutable, runner.Executable);
                if (shell == null)
                {
                    Assert.StartsWith("powershell in ", approval.Body);
                }
            }
            finally
            {
                File.Delete(journalPath);
            }
        }

        [Fact]
        public async Task PassesCyrillicPathsAndMultilineScriptsToWindowsPowerShell()
        {
            var root = Path.Combine(Path.GetTempPath(), "arni-ps-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "Октябрь - продажи.txt"), "выручка", System.Text.Encoding.UTF8);
                var workspace = new WorkspaceService();
                workspace.SetRoot(root);
                var tools = new LocalToolHost(workspace, new ProcessRunner(), new JsonlJournal(Path.Combine(root, "commands.jsonl")),
                    new CommandApproval(true), null, null);
                var args = new JObject
                {
                    ["command"] = "$file = 'Октябрь - продажи.txt'\nGet-Content -LiteralPath $file\nWrite-Output 'готово'\n@'\n=C2/SUM(C$2:C$4)\n'@",
                };
                var call = new ToolCallRecord { Id = "unicode", Name = "run_command", ArgumentsJson = args.ToString() };

                var result = await tools.ExecuteAsync("unicode-turn", 1, call, CancellationToken.None);
                var payload = JObject.Parse(result.ContentJson)["result"];
                Assert.Equal("completed", result.Status);
                Assert.Equal(0, (int?)payload?["exit_code"]);
                Assert.Equal("выручка\nготово\n=C2/SUM(C$2:C$4)", ((string?)payload?["stdout"])?.Trim().Replace("\r\n", "\n"));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Theory]
        [InlineData(false, 0, "denied")]
        [InlineData(true, 0, "completed")]
        [InlineData(true, 1, "failed")]
        public async Task RunsPythonSourceDirectlyWithApprovalAndRecordsTheResult(bool allowed, int exitCode, string status)
        {
            var root = Path.Combine(Path.GetTempPath(), "arni-python-" + Guid.NewGuid().ToString("N"));
            var projectFolder = Directory.CreateDirectory(Path.Combine(root, "Продажи")).FullName;
            try
            {
                const string code = "name = 'Октябрь - продажи.xlsx'\nprint('=C2/SUM(C$2:C$4)')";
                var approval = new CommandApproval(allowed);
                var runner = new CommandRunner { ExitCode = exitCode };
                var workspace = new WorkspaceService();
                workspace.SetRoot(root);
                var tools = new LocalToolHost(workspace, runner, new JsonlJournal(Path.Combine(root, "commands.jsonl")), approval, null!, null!);
                var arguments = new JObject { ["code"] = code, ["cwd"] = "Продажи", ["timeout_ms"] = 15000 };
                var call = new ToolCallRecord { Id = "python", Name = "run_python", ArgumentsJson = arguments.ToString() };

                var result = await tools.ExecuteAsync("python-turn", 1, call, CancellationToken.None);
                var replay = await tools.ExecuteAsync("python-turn", 1, call, CancellationToken.None);

                Assert.True(result.SideEffect);
                Assert.Equal(status, result.Status);
                Assert.Equal(result.ContentJson, replay.ContentJson);
                Assert.Equal(allowed ? 1 : 0, runner.Calls);
                Assert.Contains(code, approval.Body);
                if (allowed)
                {
                    Assert.Equal("python.exe", runner.Executable);
                    Assert.Equal(LocalToolHost.PythonArguments, runner.Arguments);
                    Assert.Equal(code, runner.Input);
                    Assert.Equal(projectFolder, runner.WorkingDirectory);
                    Assert.Equal(15000, runner.Timeout);
                    Assert.Equal(exitCode, (int?)JObject.Parse(result.ContentJson)["result"]?["exit_code"]);
                }
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private sealed class CommandApproval : IUserApproval
        {
            private readonly bool _allowed;

            public CommandApproval(bool allowed) { _allowed = allowed; }
            public bool AllowSideEffectsForSession => false;
            public string? Body { get; private set; }

            public Task<bool> ApproveAsync(string title, string body, CancellationToken cancellationToken)
            {
                Body = body;
                return Task.FromResult(_allowed);
            }
        }

        private sealed class CommandRunner : IProcessRunner
        {
            public string? Executable { get; private set; }
            public string? Arguments { get; private set; }
            public string? Input { get; private set; }
            public string? WorkingDirectory { get; private set; }
            public int Timeout { get; private set; }
            public int ExitCode { get; set; }
            public int Calls { get; private set; }

            public Task<ProcessRunResult> RunPowerShellAsync(string command, int timeoutMs, CancellationToken cancellationToken) =>
                throw new InvalidOperationException("Expected the project-aware command runner.");

            public Task<ProcessRunResult> RunProcessAsync(string fileName, string arguments, string standardInput, string workingDirectory,
                int timeoutMs, CancellationToken cancellationToken)
            {
                Calls++;
                Executable = Path.GetFileName(fileName);
                Arguments = arguments;
                Input = standardInput;
                WorkingDirectory = workingDirectory;
                Timeout = timeoutMs;
                return Task.FromResult(new ProcessRunResult { Status = "completed", ExitCode = ExitCode });
            }
        }
    }
}
