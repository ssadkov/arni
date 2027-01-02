using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace ArniLite.Core
{
    public static class BrowserProbeCode
    {
        public const string Missing = "missing";
        public const string Policy = "policy";
        public const string Launch = "launch";
        public const string Port = "port";
        public const string Closed = "closed";
    }

    public sealed class BrowserProbe
    {
        private BrowserProbe(bool ok, string product, string error)
        {
            Ok = ok;
            Product = product ?? string.Empty;
            Error = error ?? string.Empty;
        }

        public bool Ok { get; }
        public string Product { get; }
        public string Error { get; }

        public static BrowserProbe Success(string product) => new BrowserProbe(true, product, string.Empty);

        public static BrowserProbe Fail(string error) => new BrowserProbe(false, string.Empty, error);
    }

    public interface IAgentBrowser : IDisposable
    {
        Task<BrowserProbe> ProbeAsync(string kind, string executable, string profileDirectory, CancellationToken cancellationToken);

        void Close();
    }

    /// <summary>Opens the browser client only on Windows 10 and newer. Older versions never call the factory.</summary>
    public sealed class AgentBrowserGate
    {
        private readonly Func<IAgentBrowser> _create;

        public AgentBrowserGate(OsFacts os, Func<IAgentBrowser> create)
        {
            IsSupported = os != null && os.IsAtLeastWindows10;
            _create = create ?? throw new ArgumentNullException(nameof(create));
        }

        public bool IsSupported { get; }

        public IAgentBrowser Open()
        {
            if (!IsSupported)
            {
                return null;
            }

            return _create();
        }
    }

    public sealed class BrowserInstall
    {
        public const string Edge = "edge";
        public const string Chrome = "chrome";

        public BrowserInstall(string kind, string path)
        {
            Kind = kind == Chrome ? Chrome : Edge;
            Path = path ?? string.Empty;
        }

        public string Kind { get; }
        public string Path { get; }
        public string Name => Kind == Chrome ? "Google Chrome" : "Microsoft Edge";

        public static string Normalize(string kind)
        {
            return kind == Chrome ? Chrome : kind == Edge ? Edge : string.Empty;
        }
    }

    public static class BrowserLaunch
    {
        // No --remote-allow-origins: the client sends no Origin header, and a web page must not reach the debugging port.
        public static string Arguments(string profileDirectory)
        {
            var profile = (profileDirectory ?? string.Empty).Trim().TrimEnd('\\', '/');
            return "--user-data-dir=" + Quote(profile)
                + " --remote-debugging-port=0 --no-first-run --no-default-browser-check about:blank";
        }

        public static string Quote(string value)
        {
            return "\"" + (value ?? string.Empty).Replace("\"", "\\\"") + "\"";
        }
    }

    public static class DevToolsActivePort
    {
        public static bool TryParse(string text, out int port, out string browserPath)
        {
            port = 0;
            browserPath = string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var lines = text.Replace("\r", string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2)
            {
                return false;
            }

            if (!int.TryParse(lines[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
            {
                port = 0;
                return false;
            }

            browserPath = lines[1].Trim();
            if (browserPath.Length == 0 || browserPath[0] != '/' || browserPath.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                port = 0;
                browserPath = string.Empty;
                return false;
            }

            return true;
        }

        /// <summary>A file from a previous process is older than this launch. Two seconds covers a coarse filesystem clock.</summary>
        public static bool IsFresh(DateTime fileWrittenUtc, DateTime startedUtc)
        {
            return ToUtc(fileWrittenUtc) >= ToUtc(startedUtc).AddSeconds(-2);
        }

        public static bool TryEndpoint(int port, string browserPath, out Uri endpoint)
        {
            endpoint = null;
            if (port < 1 || port > 65535 || string.IsNullOrEmpty(browserPath) || browserPath[0] != '/')
            {
                return false;
            }

            return Uri.TryCreate("ws://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + browserPath, UriKind.Absolute, out endpoint);
        }

        private static DateTime ToUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Unspecified)
            {
                return DateTime.SpecifyKind(value, DateTimeKind.Utc);
            }

            return value.ToUniversalTime();
        }
    }

    public static class RemoteDebugging
    {
        public static bool IsDenied(int? policy) => policy == 0;
    }
}
