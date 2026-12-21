// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;

namespace RepoShelf.Core.Net;

public class HttpFailureException : Exception
{
    public HttpFailureException(string message, HttpStatusCode? status = null) : base(message) => Status = status;

    public HttpStatusCode? Status { get; }
}

/// <summary>
/// The only way RepoShelf talks to the network: HTTPS only, to a fixed list of GitHub hosts, with size limits.
/// Redirects are followed by hand (at most five), and each hop must again be HTTPS to an allowed host; the
/// <c>Authorization</c> header is never sent to another host.
/// </summary>
public sealed class SecureHttp : IDisposable
{
    public static readonly IReadOnlySet<string> AllowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "api.github.com",
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "raw.githubusercontent.com",
        "avatars.githubusercontent.com",
    };

    private const int MaxRedirects = 5;
    private readonly HttpClient _client;

    public SecureHttp(HttpMessageHandler? handler = null)
    {
        handler ??= new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseCookies = false,
            UseProxy = true,
        };
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        var version = typeof(SecureHttp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        UserAgent = $"RepoShelf-Windows/{(plus > 0 ? version[..plus] : version)}";
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    public string UserAgent { get; }

    /// <summary>Per-request timeout for API calls (not for downloads, which report progress instead).</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public static bool IsAllowed(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)
        && AllowedHosts.Contains(uri.IdnHost);

    /// <summary>
    /// Sends a GET request and returns the final response (after redirects). The caller disposes it.
    /// </summary>
    public async Task<HttpResponseMessage> GetAsync(Uri uri, Action<HttpRequestHeaders>? headers, HttpCompletionOption completion, CancellationToken ct)
    {
        var current = uri;
        string? authHost = null;
        for (var hop = 0; ; hop++)
        {
            if (!IsAllowed(current))
            {
                throw new HttpFailureException($"Blocked address: {current.GetLeftPart(UriPartial.Authority)}");
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            headers?.Invoke(request.Headers);
            if (request.Headers.Authorization is not null)
            {
                authHost ??= current.IdnHost;
                if (!string.Equals(authHost, current.IdnHost, StringComparison.OrdinalIgnoreCase))
                {
                    request.Headers.Authorization = null;
                }
            }
            var response = await _client.SendAsync(request, completion, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                var location = response.Headers.Location;
                response.Dispose();
                if (location is null || hop >= MaxRedirects)
                {
                    throw new HttpFailureException("Too many or invalid redirects.");
                }
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }
            return response;
        }
    }

    /// <summary>GET with a size limit; throws <see cref="HttpFailureException"/> for non-success responses.</summary>
    public async Task<byte[]> GetBytesAsync(Uri uri, long maxBytes, Action<HttpRequestHeaders>? headers, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(RequestTimeout);
        using var response = await GetAsync(uri, headers, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpFailureException($"HTTP {(int)response.StatusCode}", response.StatusCode);
        }
        return await ReadLimitedAsync(response.Content, maxBytes, cts.Token).ConfigureAwait(false);
    }

    public static async Task<byte[]> ReadLimitedAsync(HttpContent content, long maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is long declared && declared > maxBytes)
        {
            throw new HttpFailureException("The response is too large.");
        }
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                throw new HttpFailureException("The response is too large.");
            }
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    public void Dispose() => _client.Dispose();
}
