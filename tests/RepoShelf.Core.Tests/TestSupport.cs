// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RepoShelf.Core.Catalog;

namespace RepoShelf.Core.Tests;

internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rsw-test-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Sub(string name)
    {
        var p = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(p);
        return p;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>A throw-away signing key for tests (never the real catalog or release key).</summary>
internal sealed class TestKey : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public TestKey(string keyId = "test-key") => KeyId = keyId;

    public string KeyId { get; }

    public TrustedKey Trusted => new(KeyId, _key.ExportSubjectPublicKeyInfo());

    public byte[] SignatureFile(byte[] data, string? keyIdOverride = null, string algorithm = DetachedSignature.Algorithm)
    {
        var sig = _key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var json = JsonSerializer.Serialize(new
        {
            format = 1,
            signatures = new[] { new { keyId = keyIdOverride ?? KeyId, algorithm, value = Convert.ToBase64String(sig) } },
        });
        return Encoding.UTF8.GetBytes(json);
    }

    public void Dispose() => _key.Dispose();
}

internal static class CatalogJson
{
    public const string NotepadEntry = """
        {"id":"notepad-plus-plus","name":"Notepad++","source":{"provider":"github","repository":"notepad-plus-plus/notepad-plus-plus","repositoryId":33014811},
         "summary":{"en":"A fast editor.","hu":"Gyors szerkesztő."},"keywords":["text editor","szövegszerkesztő"],"category":"productivity",
         "assetFilter":"^npp\\.[0-9.]+\\.portable\\.(?:x64|arm64)\\.zip$","installType":"portable","executable":"notepad++.exe",
         "signers":[{"cn":"NOTEPAD++","o":"NOTEPAD++"}]}
        """;

    public static string Entry(string id, string repo = "o/r", string extra = "") =>
        $$"""{"id":"{{id}}","name":"App {{id}}","source":{"provider":"github","repository":"{{repo}}"},"category":"utilities"{{extra}}}""";

    public static byte[] Catalog(long serial, string generated, string expires, params string[] entries) => Encoding.UTF8.GetBytes(
        $$"""{"schemaVersion":1,"platform":"windows","catalogSerial":{{serial}},"generatedAt":"{{generated}}","expiresAt":"{{expires}}","apps":[{{string.Join(",", entries)}}]}""");

    public static byte[] Simple(long serial = 1, params string[] entries) =>
        Catalog(serial, "2026-12-01T00:00:00Z", "2027-03-01T00:00:00Z", entries.Length == 0 ? [Entry("aa")] : entries);
}

internal static class Zips
{
    /// <summary>A zip with the given entries (name → content); names are written exactly as given.</summary>
    public static byte[] Make(params (string Name, string Content)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                var e = zip.CreateEntry(name);
                using var s = e.Open();
                var b = Encoding.UTF8.GetBytes(content);
                s.Write(b, 0, b.Length);
            }
        }
        return ms.ToArray();
    }
}

/// <summary>An HTTP handler answering from a table (URL → response); everything else is 404.</summary>
internal sealed class FakeHttp : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    public List<string> Requests { get; } = [];

    public FakeHttp Json(string url, string json, string? etag = null) => Route(url, req =>
    {
        if (etag is not null && req.Headers.TryGetValues("If-None-Match", out var v) && v.Contains(etag))
        {
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        }
        var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (etag is not null)
        {
            r.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(etag);
        }
        r.Headers.Add("x-ratelimit-remaining", "59");
        r.Headers.Add("x-ratelimit-reset", "1999999999");
        return r;
    });

    public FakeHttp Bytes(string url, byte[] data) => Route(url, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });

    public FakeHttp Redirect(string url, string to) => Route(url, _ =>
    {
        var r = new HttpResponseMessage(HttpStatusCode.Found);
        r.Headers.Location = new Uri(to);
        return r;
    });

    public FakeHttp Route(string url, Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        _routes[url] = answer;
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.AbsoluteUri;
        Requests.Add(url);
        return Task.FromResult(_routes.TryGetValue(url, out var f) ? f(request) : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
