using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace EchoMonitor
{
    /// <summary>A request the server refuses before handling it; <see cref="Status"/> is the HTTP status to send.</summary>
    public sealed class HttpRequestRejectedException : Exception
    {
        public int Status { get; }

        public HttpRequestRejectedException(int status, string message) : base(message)
        {
            Status = status;
        }
    }

    /// <summary>
    /// Reads request bodies inside the game process with limits (issue #44, M5): a byte cap enforced while streaming
    /// (not only from Content-Length), a deadline for the whole body, and a nesting cap checked before any JSON parser
    /// recurses into it. A deeply nested body would otherwise overflow the stack, which cannot be caught and would take
    /// the game down.
    /// </summary>
    public static class HttpBody
    {
        public const int MaxBytes = 1024 * 1024;
        public const int MaxJsonDepth = 64;
        public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

        public static async Task<string> ReadAsync(Stream input, long contentLength, Encoding encoding, int maxBytes, TimeSpan timeout)
        {
            if (input == null) return string.Empty;
            if (contentLength > maxBytes) throw TooLarge(maxBytes);

            var buffer = new MemoryStream();
            var chunk = new byte[8192];
            var deadline = DateTime.UtcNow + timeout;
            using var cts = new CancellationTokenSource();
            while (true)
            {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) throw TimedOut();
                Task<int> read = input.ReadAsync(chunk, 0, chunk.Length, cts.Token);
                if (await Task.WhenAny(read, Task.Delay(left)).ConfigureAwait(false) != read)
                {
                    cts.Cancel();
                    _ = read.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                    throw TimedOut();
                }
                int n = await read.ConfigureAwait(false);
                if (n <= 0) break;
                if (buffer.Length + n > maxBytes) throw TooLarge(maxBytes);
                buffer.Write(chunk, 0, n);
            }
            return (encoding ?? Encoding.UTF8).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }

        /// <summary>Throws 400 if objects and arrays in <paramref name="json"/> nest deeper than <paramref name="maxDepth"/>.</summary>
        public static void CheckJsonDepth(string json, int maxDepth = MaxJsonDepth)
        {
            if (JsonDepth(json) > maxDepth)
                throw new HttpRequestRejectedException(400, $"The request JSON nests deeper than {maxDepth} levels.");
        }

        /// <summary>The deepest nesting of objects and arrays, ignoring brackets inside strings.</summary>
        public static int JsonDepth(string json)
        {
            if (string.IsNullOrEmpty(json)) return 0;
            int depth = 0, max = 0;
            bool inString = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (inString)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == '{' || c == '[') { if (++depth > max) max = depth; }
                else if ((c == '}' || c == ']') && depth > 0) depth--;
            }
            return max;
        }

        private static HttpRequestRejectedException TooLarge(int maxBytes)
            => new HttpRequestRejectedException(413, $"The request body is larger than {maxBytes / 1024} KiB.");

        private static HttpRequestRejectedException TimedOut()
            => new HttpRequestRejectedException(408, "The request body did not arrive in time.");
    }
}
