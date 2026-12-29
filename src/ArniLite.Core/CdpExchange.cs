using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ArniLite.Core
{
    public interface ICdpTransport : IDisposable
    {
        Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken);

        Task SendAsync(string json, CancellationToken cancellationToken);

        /// <summary>The next text message, or null when the socket closes.</summary>
        Task<string> ReceiveAsync(CancellationToken cancellationToken);
    }

    public sealed class CdpReply
    {
        private CdpReply(bool ok, string product, string error, string resultJson)
        {
            Ok = ok;
            Product = product ?? string.Empty;
            Error = error ?? string.Empty;
            ResultJson = resultJson ?? string.Empty;
        }

        public bool Ok { get; }
        public string Product { get; }
        public string Error { get; }
        public string ResultJson { get; }

        public static CdpReply Success(string product, string resultJson) => new CdpReply(true, product, string.Empty, resultJson);

        public static CdpReply Failure(string error) => new CdpReply(false, string.Empty, error, string.Empty);
    }

    public sealed class CdpCall
    {
        public CdpCall(int id, string json, Task<CdpReply> task)
        {
            Id = id;
            Json = json ?? string.Empty;
            Task = task;
        }

        public int Id { get; }
        public string Json { get; }
        public Task<CdpReply> Task { get; }
    }

    /// <summary>Matches CDP replies by id and carries sessionId. Events without id are ignored.</summary>
    public sealed class CdpExchange
    {
        private readonly object _gate = new object();
        private readonly Dictionary<int, TaskCompletionSource<CdpReply>> _pending = new Dictionary<int, TaskCompletionSource<CdpReply>>();
        private int _next;
        private bool _closed;

        public CdpCall Begin(string method, string sessionId, string paramsJson = null)
        {
            var id = 0;
            var waiter = new TaskCompletionSource<CdpReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                if (_closed)
                {
                    waiter.TrySetResult(CdpReply.Failure(BrowserProbeCode.Closed));
                }
                else
                {
                    id = ++_next;
                    _pending[id] = waiter;
                }
            }

            return new CdpCall(id, CdpMessage.Request(id, method, sessionId, paramsJson), waiter.Task);
        }

        public void Receive(string json)
        {
            if (!CdpMessage.TryRead(json, out var incoming))
            {
                return;
            }

            TaskCompletionSource<CdpReply> waiter;
            lock (_gate)
            {
                if (!_pending.TryGetValue(incoming.Id, out waiter))
                {
                    return;
                }

                _pending.Remove(incoming.Id);
            }

            waiter.TrySetResult(incoming.Failed
                ? CdpReply.Failure(string.IsNullOrEmpty(incoming.Error) ? BrowserProbeCode.Closed : incoming.Error)
                : CdpReply.Success(incoming.Product, incoming.ResultJson));
        }

        public void Cancel(int id, string error)
        {
            TaskCompletionSource<CdpReply> waiter = null;
            lock (_gate)
            {
                if (_pending.TryGetValue(id, out waiter))
                {
                    _pending.Remove(id);
                }
            }

            waiter?.TrySetResult(CdpReply.Failure(string.IsNullOrEmpty(error) ? BrowserProbeCode.Closed : error));
        }

        public void Close(string error)
        {
            List<TaskCompletionSource<CdpReply>> waiters;
            lock (_gate)
            {
                _closed = true;
                waiters = new List<TaskCompletionSource<CdpReply>>(_pending.Values);
                _pending.Clear();
            }

            var reply = CdpReply.Failure(string.IsNullOrEmpty(error) ? BrowserProbeCode.Closed : error);
            for (var i = 0; i < waiters.Count; i++)
            {
                waiters[i].TrySetResult(reply);
            }
        }
    }

    public sealed class CdpSession : IDisposable
    {
        private readonly ICdpTransport _transport;
        private readonly CdpExchange _exchange = new CdpExchange();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private Task _read = Task.CompletedTask;
        private int _disposed;

        public CdpSession(ICdpTransport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        public async Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken)
        {
            await _transport.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            _read = ReadLoop();
        }

        public Task<CdpReply> CallAsync(string method, string sessionId, CancellationToken cancellationToken)
        {
            return CallAsync(method, sessionId, null, cancellationToken);
        }

        public async Task<CdpReply> CallAsync(string method, string sessionId, string paramsJson, CancellationToken cancellationToken)
        {
            var call = _exchange.Begin(method, sessionId, paramsJson);
            if (call.Task.IsCompleted)
            {
                return await call.Task.ConfigureAwait(false);
            }

            try
            {
                await _transport.SendAsync(call.Json, cancellationToken).ConfigureAwait(false);
                using (cancellationToken.Register(() => _exchange.Cancel(call.Id, BrowserProbeCode.Closed)))
                {
                    return await call.Task.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                _exchange.Cancel(call.Id, BrowserProbeCode.Closed);
                throw;
            }
            catch (Exception)
            {
                _exchange.Close(BrowserProbeCode.Closed);
                return await call.Task.ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            _stop.Cancel();
            _exchange.Close(BrowserProbeCode.Closed);
            _transport.Dispose();
            _stop.Dispose();
        }

        private async Task ReadLoop()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    string message;
                    try
                    {
                        message = await _transport.ReceiveAsync(_stop.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        _exchange.Close(BrowserProbeCode.Closed);
                        return;
                    }
                    catch (Exception)
                    {
                        _exchange.Close(BrowserProbeCode.Closed);
                        return;
                    }

                    if (message == null)
                    {
                        _exchange.Close(BrowserProbeCode.Closed);
                        return;
                    }

                    _exchange.Receive(message);
                }
            }
            catch (Exception)
            {
                _exchange.Close(BrowserProbeCode.Closed);
            }
        }
    }

    internal sealed class CdpIncoming
    {
        public CdpIncoming(int id, bool failed, string error, string product, string resultJson)
        {
            Id = id;
            Failed = failed;
            Error = error ?? string.Empty;
            Product = product ?? string.Empty;
            ResultJson = resultJson ?? string.Empty;
        }

        public int Id { get; }
        public bool Failed { get; }
        public string Error { get; }
        public string Product { get; }
        public string ResultJson { get; }
    }

    internal static class CdpMessage
    {
        public static string Request(int id, string method, string sessionId, string paramsJson)
        {
            var builder = new StringBuilder();
            builder.Append("{\"id\":").Append(id.ToString(CultureInfo.InvariantCulture));
            builder.Append(",\"method\":\"").Append(Escape(method)).Append('"');
            if (!string.IsNullOrEmpty(sessionId))
            {
                builder.Append(",\"sessionId\":\"").Append(Escape(sessionId)).Append('"');
            }

            if (!string.IsNullOrEmpty(paramsJson))
            {
                builder.Append(",\"params\":").Append(paramsJson);
            }

            builder.Append('}');
            return builder.ToString();
        }

        public static bool TryRead(string json, out CdpIncoming incoming)
        {
            incoming = null;
            if (string.IsNullOrEmpty(json))
            {
                return false;
            }

            var index = 0;
            SkipWs(json, ref index);
            if (index >= json.Length || json[index] != '{')
            {
                return false;
            }

            index++;
            var hasId = false;
            var id = 0;
            var failed = false;
            var error = string.Empty;
            var product = string.Empty;
            var resultJson = string.Empty;
            while (true)
            {
                SkipWs(json, ref index);
                if (index >= json.Length)
                {
                    return false;
                }

                if (json[index] == '}')
                {
                    if (!hasId)
                    {
                        return false;
                    }

                    incoming = new CdpIncoming(id, failed, error, product, resultJson);
                    return true;
                }

                if (json[index] != '"')
                {
                    return false;
                }

                var key = ReadString(json, ref index);
                SkipWs(json, ref index);
                if (index >= json.Length || json[index] != ':')
                {
                    return false;
                }

                index++;
                SkipWs(json, ref index);
                if (key == "id")
                {
                    if (!TryReadInt(json, ref index, out id))
                    {
                        return false;
                    }

                    hasId = true;
                }
                else if (key == "error")
                {
                    failed = true;
                    error = ReadField(json, ref index, "message");
                }
                else if (key == "result")
                {
                    resultJson = CopyValue(json, ref index);
                    product = ProductOf(resultJson);
                }
                else if (!SkipValue(json, ref index))
                {
                    return false;
                }

                SkipWs(json, ref index);
                if (index < json.Length && json[index] == ',')
                {
                    index++;
                    continue;
                }

                if (index < json.Length && json[index] == '}')
                {
                    if (!hasId)
                    {
                        return false;
                    }

                    incoming = new CdpIncoming(id, failed, error, product, resultJson);
                    return true;
                }

                return false;
            }
        }

        private static string Escape(string value)
        {
            return (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string CopyValue(string json, ref int index)
        {
            var start = index;
            return SkipValue(json, ref index) ? json.Substring(start, index - start) : string.Empty;
        }

        private static string ProductOf(string resultJson)
        {
            if (string.IsNullOrEmpty(resultJson) || resultJson[0] != '{')
            {
                return string.Empty;
            }

            var index = 0;
            return ReadField(resultJson, ref index, "product");
        }

        private static string ReadField(string json, ref int index, string field)
        {
            if (index >= json.Length || json[index] != '{')
            {
                SkipValue(json, ref index);
                return string.Empty;
            }

            var found = string.Empty;
            index++;
            while (true)
            {
                SkipWs(json, ref index);
                if (index >= json.Length)
                {
                    return found;
                }

                if (json[index] == '}')
                {
                    index++;
                    return found;
                }

                if (json[index] != '"')
                {
                    return found;
                }

                var key = ReadString(json, ref index);
                SkipWs(json, ref index);
                if (index >= json.Length || json[index] != ':')
                {
                    return found;
                }

                index++;
                SkipWs(json, ref index);
                if (key == field && index < json.Length && json[index] == '"')
                {
                    found = ReadString(json, ref index);
                }
                else if (!SkipValue(json, ref index))
                {
                    return found;
                }

                SkipWs(json, ref index);
                if (index < json.Length && json[index] == ',')
                {
                    index++;
                    continue;
                }

                if (index < json.Length && json[index] == '}')
                {
                    index++;
                    return found;
                }

                return found;
            }
        }

        private static string ReadString(string json, ref int index)
        {
            index++;
            var builder = new StringBuilder();
            while (index < json.Length)
            {
                var character = json[index++];
                if (character == '\\')
                {
                    if (index < json.Length)
                    {
                        var escaped = json[index++];
                        builder.Append(escaped == 'n' ? '\n' : escaped == 'r' ? '\r' : escaped == 't' ? '\t' : escaped);
                    }

                    continue;
                }

                if (character == '"')
                {
                    return builder.ToString();
                }

                builder.Append(character);
            }

            return builder.ToString();
        }

        private static bool TryReadInt(string json, ref int index, out int value)
        {
            value = 0;
            var start = index;
            if (index < json.Length && json[index] == '-')
            {
                index++;
            }

            if (index >= json.Length || !char.IsDigit(json[index]))
            {
                index = start;
                return false;
            }

            while (index < json.Length && char.IsDigit(json[index]))
            {
                index++;
            }

            return int.TryParse(json.Substring(start, index - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        private static bool SkipValue(string json, ref int index)
        {
            if (index >= json.Length)
            {
                return false;
            }

            var character = json[index];
            if (character == '"')
            {
                ReadString(json, ref index);
                return true;
            }

            if (character == '{')
            {
                return SkipBlock(json, ref index, '{', '}');
            }

            if (character == '[')
            {
                return SkipBlock(json, ref index, '[', ']');
            }

            if (character == 't' || character == 'f' || character == 'n')
            {
                while (index < json.Length && char.IsLetter(json[index]))
                {
                    index++;
                }

                return true;
            }

            if (character == '-' || char.IsDigit(character))
            {
                if (json[index] == '-')
                {
                    index++;
                }

                while (index < json.Length && (char.IsDigit(json[index]) || json[index] == '.' || json[index] == 'e' || json[index] == 'E' || json[index] == '+' || json[index] == '-'))
                {
                    index++;
                }

                return true;
            }

            return false;
        }

        private static bool SkipBlock(string json, ref int index, char open, char close)
        {
            var depth = 0;
            var inString = false;
            var escape = false;
            for (; index < json.Length; index++)
            {
                var character = json[index];
                if (inString)
                {
                    if (escape)
                    {
                        escape = false;
                        continue;
                    }

                    if (character == '\\')
                    {
                        escape = true;
                        continue;
                    }

                    if (character == '"')
                    {
                        inString = false;
                    }

                    continue;
                }

                if (character == '"')
                {
                    inString = true;
                    continue;
                }

                if (character == open)
                {
                    depth++;
                }
                else if (character == close)
                {
                    depth--;
                    if (depth == 0)
                    {
                        index++;
                        return true;
                    }
                }
            }

            return false;
        }

        private static void SkipWs(string json, ref int index)
        {
            while (index < json.Length && char.IsWhiteSpace(json[index]))
            {
                index++;
            }
        }
    }
}
