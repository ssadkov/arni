using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ArniLite.Api;
using ArniLite.Core;
using ArniLite.Windows;
using Xunit;

namespace ArniLite.AppTests
{
    public sealed class SecurityTests : IDisposable
    {
        private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "arni-sec-" + Guid.NewGuid().ToString("N"))).FullName;
        private readonly WorkspaceService _workspace = new WorkspaceService();

        public SecurityTests()
        {
            _workspace.SetRoot(_root);
        }

        public void Dispose()
        {
            Directory.Delete(_root, true);
        }

        [Theory]
        [InlineData(".env")]
        [InlineData(".env.local")]
        [InlineData("id.pem")]
        [InlineData("keys/server.p12")]
        [InlineData(".npmrc")]
        [InlineData(".git/config")]
        public void SecretFilesAreNotReadEvenByName(string name)
        {
            var full = Path.Combine(_root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "TOKEN=1");

            Assert.Throws<IOException>(() => _workspace.Read(name, 1, 10));
            Assert.Throws<IOException>(() => _workspace.Read(name + ".", 1, 10));
            Assert.Throws<IOException>(() => _workspace.ReadPdf(name, 1, 1));
            Assert.Throws<IOException>(() => _workspace.ResolveFile(name));
            Assert.Throws<IOException>(() => _workspace.Propose(name, string.Empty, false, "x"));
        }

        [Fact]
        public void ShortNameDoesNotRevealASecretFile()
        {
            File.WriteAllText(Path.Combine(_root, ".env"), "TOKEN=1");
            foreach (var alias in new[] { "ENV~1", "env~1", ".env::$DATA" })
            {
                Assert.ThrowsAny<IOException>(() => _workspace.Read(alias, 1, 10));
            }
        }

        [Fact]
        public void OrdinaryAndBuiltFilesStayReadableAndNewEnvCanBeProposed()
        {
            Directory.CreateDirectory(Path.Combine(_root, "dist"));
            File.WriteAllText(Path.Combine(_root, "dist", "app.js"), "ok");
            Assert.Equal("ok", _workspace.Read("dist/app.js", 1, 10).Text);
            Assert.Contains("+ A=1", _workspace.Propose(".env", string.Empty, true, "A=1").Preview);
            Assert.Throws<IOException>(() => _workspace.Propose(".git/hooks/pre-commit", string.Empty, true, "x"));
        }

        [Fact]
        public void PreviewShowsEverythingThatWillBeWritten()
        {
            var content = new string('a', 500) + "TAIL_OF_LINE\n" + string.Concat(System.Linq.Enumerable.Repeat(new string('b', 150) + "\n", 100)) + "safe\u202Eevil LAST_LINE";
            var preview = _workspace.Propose("new.txt", string.Empty, true, content).Preview;
            Assert.Contains("TAIL_OF_LINE", preview);
            Assert.Contains("safe\\u202Eevil LAST_LINE", preview);
        }

        [Fact]
        public async Task ProjectModulesDoNotReplacePythonLibraries()
        {
            File.WriteAllText(Path.Combine(_root, "json.py"), "raise SystemExit('hijacked')");
            File.WriteAllText(Path.Combine(_root, "helper_of_project.py"), "value = 'проект'");
            var ran = await new ProcessRunner().RunProcessAsync("python.exe", LocalToolHost.PythonArguments,
                "from __future__ import annotations\nimport json, helper_of_project\nprint(json.dumps(1), helper_of_project.value, __name__)", _root, 30000, CancellationToken.None);
            Assert.Equal("1 проект __main__", ran.Stdout.Trim());
            Assert.Equal(0, ran.ExitCode);
        }

        [Fact]
        public void CmdRefusesCharactersItWouldReplace()
        {
            Assert.True(CmdScript.CanEncode("echo ok"));
            Assert.False(CmdScript.CanEncode("echo \U0001F600"));
        }

        [Fact]
        public async Task ConnectionToALocalAddressIsRefusedAfterThePublicCheck()
        {
            // The resolver says "public", the system resolves the same name to this computer: DNS rebinding.
            var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var uri = new Uri("http://" + Environment.MachineName + ":" + ((IPEndPoint)listener.LocalEndpoint).Port + "/");
                var pin = typeof(WebPageClient).GetMethod("PinToPublicAddresses", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
                pin.Invoke(null, new object[] { uri });
                var request = http.GetAsync(uri);
                Assert.Same(request, await Task.WhenAny(request, Task.Delay(8000)));
                await Assert.ThrowsAnyAsync<Exception>(() => request);
                Assert.False(listener.Pending());
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
