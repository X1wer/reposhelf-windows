// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Apps;

internal static class StoreJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>The user's app list (<c>apps.json</c>), saved after every change.</summary>
public sealed class AppStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private Dictionary<string, TrackedApp> _apps = new(StringComparer.Ordinal);

    public AppStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "apps.json");
        Load();
    }

    public event EventHandler? Changed;

    public IReadOnlyList<TrackedApp> All
    {
        get
        {
            lock (_lock)
            {
                return _apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }
    }

    public TrackedApp? Get(string key)
    {
        lock (_lock)
        {
            return _apps.GetValueOrDefault(key);
        }
    }

    public TrackedApp? FindByRepository(string owner, string repo, long? repositoryId)
    {
        lock (_lock)
        {
            return _apps.Values.FirstOrDefault(a => (repositoryId is not null && a.RepositoryId == repositoryId)
                || string.Equals(a.RepositoryPath, $"{owner}/{repo}", StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Changes an app (or adds it) and saves the list.</summary>
    public TrackedApp Update(string key, Func<TrackedApp?, TrackedApp> change)
    {
        TrackedApp result;
        lock (_lock)
        {
            result = change(_apps.GetValueOrDefault(key));
            _apps[key] = result;
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public void Remove(string key)
    {
        lock (_lock)
        {
            if (!_apps.Remove(key))
            {
                return;
            }
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Load()
    {
        var file = AtomicFile.ReadJson<AppsFile>(_path, StoreJson.Options);
        if (file?.Apps is not null)
        {
            _apps = file.Apps.Where(a => !string.IsNullOrEmpty(a.Key)).GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        }
    }

    private void Save() => AtomicFile.WriteJson(_path, new AppsFile { Version = 1, Apps = _apps.Values.ToList() }, StoreJson.Options);

    private sealed class AppsFile
    {
        public int Version { get; set; }

        public List<TrackedApp> Apps { get; set; } = [];
    }
}

public enum HistoryKind
{
    Installed,
    Updated,
    Uninstalled,
    Failed,
    Blocked,
    Warning,
    UpdateFound,
    CatalogUpdated,
    SelfUpdated,
}

public sealed record HistoryEntry(DateTimeOffset At, HistoryKind Kind, string? AppKey, string? AppName, string? FromVersion, string? ToVersion, string? Detail);

/// <summary>The update history (<c>history.json</c>), newest first, at most <see cref="MaxEntries"/> entries.</summary>
public sealed class HistoryStore
{
    public const int MaxEntries = 2000;
    private readonly string _path;
    private readonly object _lock = new();
    private List<HistoryEntry> _entries;

    public HistoryStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "history.json");
        _entries = AtomicFile.ReadJson<List<HistoryEntry>>(_path, StoreJson.Options) ?? [];
    }

    public event EventHandler? Changed;

    public IReadOnlyList<HistoryEntry> All
    {
        get
        {
            lock (_lock)
            {
                return _entries.ToList();
            }
        }
    }

    public void Add(HistoryEntry entry)
    {
        lock (_lock)
        {
            _entries.Insert(0, entry);
            if (_entries.Count > MaxEntries)
            {
                _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
            }
            try
            {
                AtomicFile.WriteJson(_path, _entries, StoreJson.Options);
            }
            catch (IOException)
            {
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries = [];
            AtomicFile.WriteJson(_path, _entries, StoreJson.Options);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
