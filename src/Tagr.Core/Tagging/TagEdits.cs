using Tagr.Core.Models;

namespace Tagr.Core.Tagging;

/// <summary>Tags that can be edited by hand or filtered on.</summary>
public enum TagField
{
    Title,
    Artist,
    Album,
    Year,
    Genre,
}

/// <summary>Values typed in by the user, which win over both the file and the matched song.</summary>
public sealed class TagEdits
{
    // A key with a null value means "clear this tag".
    private readonly Dictionary<TagField, string?> _values = [];

    public int Count => _values.Count;

    public bool Has(TagField field) => _values.ContainsKey(field);

    /// <summary>The value of one field as text ("" when empty).</summary>
    public static string Get(TagData tags, TagField field) => field switch
    {
        TagField.Title => tags.Title ?? "",
        TagField.Artist => tags.Artist ?? "",
        TagField.Album => tags.Album ?? "",
        TagField.Year => tags.Year is null or 0 ? "" : tags.Year.Value.ToString(),
        TagField.Genre => tags.Genre ?? "",
        _ => "",
    };

    /// <summary>True when <paramref name="text"/> is a usable value for <paramref name="field"/> (a year must be a number).</summary>
    public static bool IsValid(TagField field, string? text) =>
        field != TagField.Year || string.IsNullOrWhiteSpace(text) || (uint.TryParse(text.Trim(), out var y) && y is > 0 and < 10000);

    /// <summary>
    /// Records what the user typed. Typing back the value that would be written anyway removes the edit.
    /// Returns false if the value isn't valid for the field.
    /// </summary>
    public bool Set(TagField field, string? text, TagData withoutEdits)
    {
        if (!IsValid(field, text)) return false;
        var value = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if ((value ?? "") == Get(withoutEdits, field).Trim()) _values.Remove(field);
        else _values[field] = value;
        return true;
    }

    public void Clear() => _values.Clear();

    /// <summary>Returns <paramref name="tags"/> with the user's values put in.</summary>
    public TagData ApplyTo(TagData tags)
    {
        var result = tags;
        foreach (var (field, value) in _values)
        {
            result = field switch
            {
                TagField.Title => result with { Title = value },
                TagField.Artist => result with { Artist = value },
                TagField.Album => result with { Album = value },
                TagField.Year => result with { Year = value is null ? null : uint.Parse(value) },
                TagField.Genre => result with { Genre = value },
                _ => result,
            };
        }
        return result;
    }
}
