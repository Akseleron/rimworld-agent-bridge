using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace AgentBridge
{
    internal sealed class HttpConnection(Stream stream, TimeProvider? clock = null)
    {
        internal sealed record Request(string Method, string Path, Dictionary<string, string> Headers, string Body, bool KeepAlive);

        internal const int MaxHeaderBytes = 64 * 1024;
        private const int MaxLineBytes = 16 * 1024, MaxFields = 100, MaxBodyBytes = 8 * 1024 * 1024;
        private static readonly TimeSpan Idle = TimeSpan.FromSeconds(60), HeadersTime = TimeSpan.FromSeconds(15),
            BodyTime = TimeSpan.FromSeconds(30), WriteTime = TimeSpan.FromSeconds(15);

        // Один буфер на соединение. После тела в нём может остаться начало следующего запроса.
        private readonly byte[] input = new byte[4096];
        private int offset, end;
        private bool first = true;

        private bool Fill(CancellationToken token)
        {
            if (offset < end) return true;
            offset = 0;
            end = stream.ReadAsync(input, 0, input.Length, token).GetAwaiter().GetResult();
            return end != 0;
        }

        private string ReadLine(ref int remaining, CancellationToken token)
        {
            var line = new StringBuilder();
            while (Fill(token))
            {
                int b = input[offset++];
                if (--remaining < 0) throw new IOException("HTTP headers too large");
                if (b == '\n') return line.ToString();
                if (b == '\r')
                {
                    if (!Fill(token) || input[offset++] != '\n' || --remaining < 0)
                        throw new IOException("invalid HTTP line ending");
                    return line.ToString();
                }
                if (line.Length >= MaxLineBytes || (b < 32 && b != '\t') || b == 127)
                    throw new IOException("invalid HTTP line");
                line.Append((char)b);
            }
            throw new EndOfStreamException();
        }

        internal Request? ReadRequest()
        {
            // Срок общий для всей фазы, отдельные порции данных его не продлевают.
            using var timer = new CancellationTokenSource(first ? HeadersTime : Idle, clock ?? TimeProvider.System);
            var token = timer.Token;
            if (!Fill(token)) return null;
            if (!first) timer.CancelAfter(HeadersTime);
            first = false;
            int remaining = MaxHeaderBytes;
            var parts = ReadLine(ref remaining, token).Split(' ', 3);
            if (parts.Length != 3 || parts[0].Length == 0 || parts[1].Length == 0 ||
                parts[2] is not ("HTTP/1.1" or "HTTP/1.0")) throw new IOException("invalid request line");

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool close = parts[2] == "HTTP/1.0";
            for (int fields = 0; ; fields++)
            {
                string line = ReadLine(ref remaining, token);
                if (line.Length == 0) break;
                int colon = line.IndexOf(':');
                if (fields >= MaxFields || colon <= 0) throw new IOException("invalid HTTP headers");
                var name = line[..colon];
                foreach (char ch in name)
                    if (!char.IsAsciiLetterOrDigit(ch) && !"!#$%&'*+-.^_`|~".Contains(ch))
                        throw new IOException("invalid field name");
                string value = line[(colon + 1)..].Trim(' ', '\t');
                if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("unsupported transfer encoding");
                if (headers.ContainsKey(name) && (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("X-Token", StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("duplicate HTTP field");
                if (name.Equals("Connection", StringComparison.OrdinalIgnoreCase))
                    foreach (var option in value.Split(','))
                        close |= option.Trim().Equals("close", StringComparison.OrdinalIgnoreCase);
                headers[name] = value;
            }
            int length = 0;
            if (headers.TryGetValue("Content-Length", out string? size))
            {
                if (!int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out length) ||
                    length > MaxBodyBytes) throw new IOException("invalid content length");
            }
            else if (parts[0] == "POST") throw new IOException("missing content length");
            token.ThrowIfCancellationRequested();

            if (length > 0) timer.CancelAfter(BodyTime);
            byte[] body = new byte[length];
            int read = Math.Min(length, end - offset);
            Buffer.BlockCopy(input, offset, body, 0, read);
            offset += read;
            while (read < length)
            {
                int n = stream.ReadAsync(body, read, length - read, token).GetAwaiter().GetResult();
                if (n == 0) throw new EndOfStreamException();
                read += n;
            }
            token.ThrowIfCancellationRequested();
            return new Request(parts[0], parts[1], headers, Encoding.UTF8.GetString(body), !close);
        }

        internal void WriteResponse(int status, string body, bool keepAlive)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " " + Reason(status) +
                "\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: " + bytes.Length +
                "\r\nConnection: " + (keepAlive ? "keep-alive" : "close") + "\r\n\r\n");
            using var timer = new CancellationTokenSource(WriteTime, clock ?? TimeProvider.System);
            var token = timer.Token;
            stream.WriteAsync(head, 0, head.Length, token).GetAwaiter().GetResult();
            stream.WriteAsync(bytes, 0, bytes.Length, token).GetAwaiter().GetResult();
            stream.FlushAsync(token).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
        }

        private static string Reason(int s) => s switch
        {
            200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 405 => "Method Not Allowed",
            503 => "Service Unavailable", 504 => "Gateway Timeout", _ => "Error"
        };
    }
}
