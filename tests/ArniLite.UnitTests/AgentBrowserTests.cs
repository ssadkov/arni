using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ArniLite.Api;
using ArniLite.Core;
using ArniLite.Storage;
using Xunit;

namespace ArniLite.UnitTests
{
    public class AgentBrowserTests
    {
        [Theory]
        [InlineData(6, 1)]
        [InlineData(6, 2)]
        [InlineData(6, 3)]
        public void OldWindowsDoesNotCreateTheBrowser(int major, int minor)
        {
            var calls = 0;
            var gate = new AgentBrowserGate(new OsFacts { Major = major, Minor = minor }, () =>
            {
                calls++;
                return new FakeBrowser();
            });

            Assert.False(gate.IsSupported);
            Assert.Null(gate.Open());
            Assert.Equal(0, calls);
        }

        [Fact]
        public void Windows10CreatesTheBrowser()
        {
            var calls = 0;
            var gate = new AgentBrowserGate(new OsFacts { Major = 10 }, () =>
            {
                calls++;
                return new FakeBrowser();
            });

            Assert.True(gate.IsSupported);
            Assert.NotNull(gate.Open());
            Assert.Equal(1, calls);
        }

        [Fact]
        public void LaunchArgumentsUseASeparateProfileAndAllowTheSocket()
        {
            var arguments = BrowserLaunch.Arguments(@"C:\Users\A B\profile\");
            Assert.Contains("--user-data-dir=\"C:\\Users\\A B\\profile\"", arguments);
            Assert.Contains("--remote-debugging-port=0", arguments);
            Assert.DoesNotContain("--remote-allow-origins", arguments);
            Assert.Contains("--no-first-run", arguments);
            Assert.Contains("--no-default-browser-check", arguments);
            Assert.EndsWith("about:blank", arguments);
        }

        [Fact]
        public void DevToolsActivePortParsesTheListeningEndpoint()
        {
            Assert.True(DevToolsActivePort.TryParse("9222\r\n/devtools/browser/abc-1\r\n", out var port, out var path));
            Assert.Equal(9222, port);
            Assert.Equal("/devtools/browser/abc-1", path);
            Assert.True(DevToolsActivePort.TryEndpoint(port, path, out var endpoint));
            Assert.Equal("ws://127.0.0.1:9222/devtools/browser/abc-1", endpoint.AbsoluteUri);

            Assert.False(DevToolsActivePort.TryParse("0\n/devtools/browser/x", out _, out _));
            Assert.False(DevToolsActivePort.TryParse("9222\n", out _, out _));
            Assert.False(DevToolsActivePort.TryParse("nope\n/devtools/browser/x", out _, out _));
            Assert.False(DevToolsActivePort.TryParse("9222\ndevtools/browser/x", out _, out _));
        }

        [Fact]
        public void StaleDevToolsFileIsRejected()
        {
            var started = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
            Assert.False(DevToolsActivePort.IsFresh(started.AddSeconds(-3), started));
            Assert.True(DevToolsActivePort.IsFresh(started.AddSeconds(-2), started));
            Assert.True(DevToolsActivePort.IsFresh(started.AddSeconds(1), started));
        }

        [Fact]
        public void RemoteDebuggingPolicyZeroBlocksTheBrowser()
        {
            Assert.False(RemoteDebugging.IsDenied(null));
            Assert.False(RemoteDebugging.IsDenied(1));
            Assert.True(RemoteDebugging.IsDenied(0));
        }

        [Fact]
        public async Task CdpRepliesMatchByIdAndCarrySessionId()
        {
            var exchange = new CdpExchange();
            var first = exchange.Begin("Browser.getVersion", null);
            var second = exchange.Begin("Target.attachToTarget", "session-9");
            Assert.DoesNotContain("sessionId", first.Json);
            Assert.Contains("\"sessionId\":\"session-9\"", second.Json);
            Assert.Contains("\"method\":\"Browser.getVersion\"", first.Json);

            exchange.Receive("{\"method\":\"Target.targetCreated\",\"params\":{\"targetInfo\":{\"targetId\":\"t\"}}}");
            Assert.False(first.Task.IsCompleted);
            exchange.Receive("{\"id\":2,\"result\":{\"product\":\"Chrome/1.2.3\",\"targetId\":\"abc\"}}");
            var secondReply = await second.Task;
            Assert.Equal("Chrome/1.2.3", secondReply.Product);
            Assert.Contains("\"targetId\":\"abc\"", secondReply.ResultJson);
            exchange.Receive("{\"id\":1,\"error\":{\"code\":-32000,\"message\":\"denied\"}}");
            var firstReply = await first.Task;
            Assert.False(firstReply.Ok);
            Assert.Equal("denied", firstReply.Error);
            exchange.Receive("{\"id\":2,\"result\":{\"product\":\"late\"}}");
            Assert.Equal("Chrome/1.2.3", (await second.Task).Product);

            var created = exchange.Begin("Target.createTarget", null, "{\"url\":\"http://127.0.0.1/\"}");
            Assert.Contains("\"params\":{\"url\":\"http://127.0.0.1/\"}", created.Json);
            exchange.Close(BrowserProbeCode.Closed);
            var third = exchange.Begin("Browser.getVersion", null);
            var thirdReply = await third.Task;
            Assert.Equal(BrowserProbeCode.Closed, thirdReply.Error);
        }

        [Fact]
        public async Task SocketDropFailsThePendingCall()
        {
            var transport = new DropTransport();
            using (var session = new CdpSession(transport))
            {
                await session.ConnectAsync(new Uri("ws://127.0.0.1/devtools/browser/test"), CancellationToken.None);
                var pending = session.CallAsync("Browser.getVersion", "page-1", CancellationToken.None);
                var until = DateTime.UtcNow.AddSeconds(2);
                while (transport.Sent.Count == 0 && DateTime.UtcNow < until)
                {
                    await Task.Yield();
                }

                transport.Drop();
                var reply = await pending;
                Assert.False(reply.Ok);
                Assert.Equal(BrowserProbeCode.Closed, reply.Error);
                Assert.Contains("\"sessionId\":\"page-1\"", transport.Sent[0]);
            }
        }

        [Fact]
        public void LocalPageAddressIsAllowedAndTheQueryStaysOutOfTheLog()
        {
            var uri = BrowserAddress.Check("http://127.0.0.1:54321/form?token=secret#part", out var reason);
            Assert.True(string.IsNullOrEmpty(reason));
            Assert.Equal("http://127.0.0.1:54321/form", BrowserAddress.ForLog(uri));
            Assert.Equal("http://127.0.0.1:54321", BrowserAddress.Origin("http://127.0.0.1:54321/form"));
            Assert.True(BrowserAddress.IsLocal("http://192.168.0.1/admin"));
            Assert.True(BrowserAddress.IsLocal("http://[::1]:3000/"));
            Assert.True(BrowserAddress.IsLocal("http://2130706433/"));
            Assert.True(BrowserAddress.IsLocal("http://router/"));
            Assert.True(BrowserAddress.IsLocal("http://app.localhost./"));
            Assert.False(BrowserAddress.IsLocal("https://example.com/"));
            Assert.Null(BrowserAddress.Check("file:///C:/secret.html", out _));
            Assert.Null(BrowserAddress.Check("javascript:alert(1)", out _));
            var entry = BrowserJournal.Entry("browser_open", BrowserAddress.ForLog(uri));
            Assert.Contains("http://127.0.0.1:54321/form", entry);
            Assert.DoesNotContain("secret", entry);
            Assert.DoesNotContain("textbox", entry);
        }

        [Fact]
        public void SnapshotListsInteractiveRefsBeforeText()
        {
            var text = AxSnapshot.Format(new[]
            {
                new AxElement { Role = "heading", Name = "Form", Interactive = false },
                new AxElement { Role = "textbox", Name = "Name", Value = "Ada", BackendNodeId = 7, Interactive = true },
                new AxElement { Role = "StaticText", Name = "Hello", Interactive = false },
            }, 400, out var truncated, out var bindings);
            Assert.False(truncated);
            Assert.StartsWith("e1 textbox \"Name\" value=\"Ada\"", text);
            Assert.Contains("e2 heading \"Form\"", text);
            Assert.Contains("e3 StaticText \"Hello\"", text);
            Assert.Equal(7, bindings[0].BackendNodeId);
        }

        [Fact]
        public void ThirdIdenticalSnapshotStopsTheTurn()
        {
            var stall = new SnapshotStall();
            Assert.False(stall.Observe("turn-1", "tab", "e1 textbox"));
            Assert.False(stall.Observe("turn-1", "tab", "e1 textbox"));
            Assert.True(stall.Observe("turn-1", "tab", "e1 textbox"));
            Assert.False(stall.Observe("turn-1", "tab", "e1 textbox \"changed\""));
            Assert.False(stall.Observe("turn-1", "other", "e1 textbox"));
            Assert.False(stall.Observe("turn-2", "tab", "e1 textbox"));
        }

        [Fact]
        public void ClickAndTypePromptsFollowTheWhitelist()
        {
            Assert.True(BrowserAction.NeedsPrompt(false, "button", false, true));
            Assert.True(BrowserAction.NeedsPrompt(false, "link", true, true));
            Assert.True(BrowserAction.NeedsPrompt(false, "menuitem", false, true));
            Assert.True(BrowserAction.NeedsPrompt(false, "generic", false, true));
            Assert.False(BrowserAction.NeedsPrompt(false, "checkbox", false, true));
            Assert.False(BrowserAction.NeedsPrompt(false, "switch", true, true));
            Assert.True(BrowserAction.NeedsPrompt(false, "checkbox", false, false));
            Assert.False(BrowserAction.NeedsPrompt(true, "textbox", false, true));
            Assert.True(BrowserAction.NeedsPrompt(true, "textbox", false, false));
            Assert.True(BrowserAction.IsSensitive("password", ""));
            Assert.True(BrowserAction.IsSensitive("text", "cc-number"));
            Assert.True(BrowserAction.IsSensitive("text", "one-time-code"));
            Assert.True(BrowserAction.IsSensitive("text", "current-password"));
            Assert.True(BrowserAction.IsSensitive("text", "", "Код из СМС"));
            Assert.True(BrowserAction.IsSensitive("tel", "", "CVV"));
            Assert.True(BrowserAction.IsSensitive("text", "", "Seed phrase"));
            Assert.False(BrowserAction.IsSensitive("text", "", "Shipping address"));
            Assert.False(BrowserAction.IsSensitive("text", "username"));
            Assert.True(BrowserAction.ValuesMatch(" Ada ", "Ada"));
            Assert.True(BrowserAction.ValuesMatch("4155551212", "(415) 555-1212"));
            Assert.False(BrowserAction.ValuesMatch("4155551212", "415555121"));
            Assert.False(BrowserAction.ValuesMatch("Ada", "Adam"));
        }

        [Fact]
        public void AnActionResetsTheIdenticalSnapshotStreak()
        {
            var stall = new SnapshotStall();
            Assert.False(stall.Observe("turn-1", "tab", "same"));
            Assert.False(stall.Observe("turn-1", "tab", "same"));
            stall.Act("turn-1", "tab");
            Assert.False(stall.Observe("turn-1", "tab", "same"));
            Assert.False(stall.Observe("turn-1", "tab", "same"));
            Assert.True(stall.Observe("turn-1", "tab", "same"));
        }

        [Fact]
        public void BrowserToolsAreAddedOnlyWhenTheBrowserIsOn()
        {
            Assert.Null(ToolSchemas.MergeBrowser(null, false));
            var merged = ToolSchemas.MergeBrowser(null, true);
            Assert.Equal(new[] { "browser_open", "browser_read", "browser_click", "browser_type" }, new[]
            {
                (string)merged[0]["function"]["name"],
                (string)merged[1]["function"]["name"],
                (string)merged[2]["function"]["name"],
                (string)merged[3]["function"]["name"],
            });
        }

        [Fact]
        public void BrowserChoiceIsStored()
        {
            var directory = Path.Combine(Path.GetTempPath(), "arni-browser-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var path = Path.Combine(directory, "preferences.json");
                var store = new PreferencesStore(path);
                Assert.False(store.Value.AgentBrowserEnabled);
                store.Value.AgentBrowserEnabled = true;
                store.Value.AgentBrowserKind = BrowserInstall.Chrome;
                store.Save();
                var restored = new PreferencesStore(path);
                Assert.True(restored.Value.AgentBrowserEnabled);
                Assert.Equal(BrowserInstall.Chrome, restored.Value.AgentBrowserKind);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        private sealed class FakeBrowser : IAgentBrowser
        {
            public Task<BrowserProbe> ProbeAsync(string kind, string executable, string profileDirectory, CancellationToken cancellationToken)
            {
                return Task.FromResult(BrowserProbe.Success("test"));
            }

            public void Close()
            {
            }

            public void Dispose()
            {
            }
        }

        private sealed class DropTransport : ICdpTransport
        {
            private readonly TaskCompletionSource<string> _receive = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            public List<string> Sent { get; } = new List<string>();

            public Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken) => Task.CompletedTask;

            public Task SendAsync(string json, CancellationToken cancellationToken)
            {
                Sent.Add(json);
                return Task.CompletedTask;
            }

            public Task<string> ReceiveAsync(CancellationToken cancellationToken)
            {
                cancellationToken.Register(() => _receive.TrySetCanceled());
                return _receive.Task;
            }

            public void Drop() => _receive.TrySetException(new IOException("reset"));

            public void Dispose()
            {
                _receive.TrySetCanceled();
            }
        }
    }
}
