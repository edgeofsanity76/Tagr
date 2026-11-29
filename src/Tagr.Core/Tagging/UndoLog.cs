using System.Text.Json;
using Tagr.Core.Models;

namespace Tagr.Core.Tagging;

public sealed record UndoEntry(string Path, TagData Before, TagData After);

/// <summary>Keeps a record of each batch of tag updates in %LocalAppData%\Tagr\undo so it can be reversed.</summary>
public sealed class UndoLog
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly string _folder;

    public UndoLog(string? folder = null)
    {
        _folder = folder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tagr", "undo");
    }

    public string Save(IReadOnlyList<UndoEntry> entries)
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(entries, Json));
        return path;
    }

    public (string File, IReadOnlyList<UndoEntry> Entries)? LoadLatest()
    {
        if (!Directory.Exists(_folder)) return null;
        var latest = Directory.EnumerateFiles(_folder, "*.json").OrderDescending(StringComparer.Ordinal).FirstOrDefault();
        if (latest is null) return null;
        var entries = JsonSerializer.Deserialize<List<UndoEntry>>(File.ReadAllText(latest), Json) ?? [];
        return (latest, entries);
    }

    public void Remove(string file) => File.Delete(file);
}
