using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArniLite.Core;
using ArniLite.Storage;
using ArniLite.Windows;
using Xunit;

namespace ArniLite.AppTests
{
    public class AgentBrowserViewTests
    {
        [Fact]
        public async Task Windows7DoesNotCreateTheBrowserClient()
        {
            var calls = 0;
            var directory = Path.Combine(Path.GetTempPath(), "arni-browser-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var store = new PreferencesStore(Path.Combine(directory, "preferences.json"));
                var view = new AgentBrowserViewModel(new OsFacts { Major = 6, Minor = 1 }, store, () =>
                {
                    calls++;
                    return new IdleBrowser();
                });
                Assert.False(view.IsSupported);
                view.Enabled = true;
                await view.CheckAsync();
                Assert.Equal(0, calls);
                view.Dispose();
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [Fact]
        public async Task LiveBrowserReportsItsVersion()
        {
            if (Environment.GetEnvironmentVariable("ARNI_BROWSER_PROBE") != "1")
            {
                return;
            }

            var found = InstalledBrowsers.Find();
            Assert.NotEmpty(found);
            for (var i = 0; i < found.Count; i++)
            {
                var browser = found[i];
                var profile = Path.Combine(Path.GetTempPath(), "arni-browser-probe-" + browser.Kind + "-" + Guid.NewGuid().ToString("N"));
                using (var client = new EdgeChromeBrowser())
                {
                    var result = await client.ProbeAsync(browser.Kind, browser.Path, profile, CancellationToken.None);
                    Assert.True(result.Ok, browser.Kind + " " + result.Error);
                    Assert.Contains("/", result.Product);
                    var again = await client.ProbeAsync(browser.Kind, browser.Path, profile, CancellationToken.None);
                    Assert.True(again.Ok, browser.Kind + " reconnect " + again.Error);
                }

                if (i == 0)
                {
                    using (var restarted = new EdgeChromeBrowser())
                    {
                        var relaunch = await restarted.ProbeAsync(browser.Kind, browser.Path, profile, CancellationToken.None);
                        Assert.True(relaunch.Ok, browser.Kind + " relaunch " + relaunch.Error);
                    }
                }

                try
                {
                    Directory.Delete(profile, true);
                }
                catch (IOException)
                {
                }
            }
        }

        [Fact]
        public void AccessibilityTreeNumbersFields()
        {
            const string json = "{\"nodes\":["
                + "{\"nodeId\":\"1\",\"role\":{\"value\":\"RootWebArea\"},\"name\":{\"value\":\"Form\"},\"childIds\":[\"2\",\"3\"],\"backendDOMNodeId\":1},"
                + "{\"nodeId\":\"2\",\"role\":{\"value\":\"textbox\"},\"name\":{\"value\":\"Name\"},\"value\":{\"value\":\"Ada\"},\"backendDOMNodeId\":4,\"childIds\":[]},"
                + "{\"nodeId\":\"3\",\"ignored\":true,\"role\":{\"value\":\"generic\"},\"childIds\":[\"4\"]},"
                + "{\"nodeId\":\"4\",\"role\":{\"value\":\"StaticText\"},\"name\":{\"value\":\"Hello\"},\"backendDOMNodeId\":5}"
                + "]}";
            var text = AxSnapshot.Format(AxTree.Parse(json), 400, out var truncated, out var bindings);
            Assert.False(truncated);
            Assert.Contains("e1 textbox \"Name\" value=\"Ada\"", text);
            Assert.Contains("e2 RootWebArea \"Form\"", text);
            Assert.Contains("e3 StaticText \"Hello\"", text);
            Assert.Equal(4, bindings[0].BackendNodeId);
            Assert.DoesNotContain("generic", text);
        }

        [Fact]
        public async Task LiveBrowserReadsALocalForm()
        {
            if (Environment.GetEnvironmentVariable("ARNI_BROWSER_PROBE") != "1")
            {
                return;
            }

            var found = InstalledBrowsers.Find();
            Assert.NotEmpty(found);
            var browser = found[0];
            var profile = Path.Combine(Path.GetTempPath(), "arni-browser-form-" + Guid.NewGuid().ToString("N"));
            using (var form = LocalForm.Start())
            using (var client = new EdgeChromeBrowser())
            {
                var page = await client.OpenPageAsync(browser.Kind, browser.Path, profile, form.Url, CancellationToken.None);
                Assert.True(page.Ok, page.Error + "\n" + page.Tree);
                Assert.Contains("e1", page.Tree);
                Assert.Contains("Name", page.Tree);
                Assert.Contains("City", page.Tree);
                var again = await client.ReadPageAsync(browser.Kind, browser.Path, profile, page.Tab, CancellationToken.None);
                Assert.True(again.Ok, again.Error);
                Assert.Contains("e1", again.Tree);
                Assert.True(again.Snapshot > page.Snapshot);
            }

            try
            {
                Directory.Delete(profile, true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public async Task LiveBrowserFillsAForm()
        {
            if (Environment.GetEnvironmentVariable("ARNI_BROWSER_PROBE") != "1")
            {
                return;
            }

            var found = InstalledBrowsers.Find();
            Assert.NotEmpty(found);
            var browser = found[0];
            var profile = Path.Combine(Path.GetTempPath(), "arni-browser-fill-" + Guid.NewGuid().ToString("N"));
            using (var form = LocalForm.Start())
            using (var client = new EdgeChromeBrowser())
            {
                var page = await client.OpenPageAsync(browser.Kind, browser.Path, profile, form.Url, CancellationToken.None);
                Assert.True(page.Ok, page.Error);
                page = await TypeField(client, browser, profile, page, "Name", "Sam");
                page = await TypeField(client, browser, profile, page, "React", "Ada");
                page = await TypeField(client, browser, profile, page, "Phone", "4155551212");
                var password = Ref(page.Tree, "Password");
                var refused = await client.TypeAsync(browser.Kind, browser.Path, profile, page.Tab, page.Snapshot, password, "secret-value", CancellationToken.None);
                Assert.Equal("sensitive", refused.Error);
                var agree = Ref(page.Tree, "Agree");
                var clicked = await client.ClickAsync(browser.Kind, browser.Path, profile, page.Tab, page.Snapshot, agree, CancellationToken.None);
                Assert.True(clicked.Ok, clicked.Error);
                Assert.Contains("Form", clicked.Tree);
                Assert.DoesNotContain("Submitted", clicked.Tree);
            }

            try
            {
                Directory.Delete(profile, true);
            }
            catch (IOException)
            {
            }
        }

        private static async Task<BrowserPage> TypeField(EdgeChromeBrowser client, BrowserInstall browser, string profile, BrowserPage page, string name, string text)
        {
            var reference = Ref(page.Tree, name);
            var typed = await client.TypeAsync(browser.Kind, browser.Path, profile, page.Tab, page.Snapshot, reference, text, CancellationToken.None);
            Assert.True(typed.Ok, name + " " + typed.Error + " actual=" + typed.Actual);
            Assert.True(BrowserAction.ValuesMatch(text, typed.Actual), name + " kept " + typed.Actual);
            return typed.Page;
        }

        private static string Ref(string tree, string name)
        {
            var lines = (tree ?? string.Empty).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains("\"" + name + "\""))
                {
                    var space = lines[i].IndexOf(' ');
                    return space > 0 ? lines[i].Substring(0, space) : string.Empty;
                }
            }

            return string.Empty;
        }

        private sealed class LocalForm : IDisposable
        {
            private readonly HttpListener _listener;
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            public string Url { get; }

            private LocalForm(HttpListener listener, string url)
            {
                _listener = listener;
                Url = url;
            }

            public static LocalForm Start()
            {
                var tcp = new TcpListener(IPAddress.Loopback, 0);
                tcp.Start();
                var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
                tcp.Stop();
                var prefix = "http://127.0.0.1:" + port + "/";
                var listener = new HttpListener();
                listener.Prefixes.Add(prefix);
                listener.Start();
                var form = new LocalForm(listener, prefix);
                Task.Run(() => form.Loop());
                return form;
            }

            public void Dispose()
            {
                _stop.Cancel();
                _listener.Close();
            }

            private async Task Loop()
            {
                var body = Encoding.UTF8.GetBytes("<!DOCTYPE html><html><head><title>Form</title></head><body>"
                    + "<input aria-label=\"Name\"><input aria-label=\"City\">"
                    + "<input id=\"react\" aria-label=\"React\">"
                    + "<input id=\"phone\" aria-label=\"Phone\">"
                    + "<input id=\"secret\" type=\"password\" aria-label=\"Password\" autocomplete=\"current-password\">"
                    + "<input id=\"agree\" type=\"checkbox\" aria-label=\"Agree\">"
                    + "<button type=\"button\" id=\"send\" aria-label=\"Submit\">Submit</button>"
                    + "<script>"
                    + "var state='';var el=document.getElementById('react');function render(){if(el.value!==state)el.value=state;}"
                    + "el.addEventListener('input',function(){state=el.value;render();});setInterval(render,50);"
                    + "var phone=document.getElementById('phone');"
                    + "phone.addEventListener('beforeinput',function(e){if(e.data&&e.data.length>1)e.preventDefault();});"
                    + "phone.addEventListener('input',function(){var d=phone.value.replace(/\\D/g,'').slice(0,10);var out=d;"
                    + "if(d.length>3){out='('+d.slice(0,3)+') '+d.slice(3,6);if(d.length>6)out+='-'+d.slice(6);}else if(d.length>0)out='('+d;"
                    + "phone.value=out;});"
                    + "document.getElementById('send').addEventListener('click',function(){document.title='Submitted';});"
                    + "</script></body></html>");
                while (!_stop.IsCancellationRequested)
                {
                    HttpListenerContext context;
                    try
                    {
                        context = await _listener.GetContextAsync();
                    }
                    catch (Exception)
                    {
                        return;
                    }

                    context.Response.ContentType = "text/html; charset=utf-8";
                    context.Response.ContentLength64 = body.Length;
                    await context.Response.OutputStream.WriteAsync(body, 0, body.Length);
                    context.Response.Close();
                }
            }
        }

        private sealed class IdleBrowser : IAgentBrowser
        {
            public Task<BrowserProbe> ProbeAsync(string kind, string executable, string profileDirectory, CancellationToken cancellationToken)
            {
                return Task.FromResult(BrowserProbe.Fail(BrowserProbeCode.Launch));
            }

            public void Close()
            {
            }

            public void Dispose()
            {
            }
        }
    }
}
