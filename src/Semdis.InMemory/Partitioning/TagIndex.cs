using System.Runtime.InteropServices;
using Semdis.Abstractions.Results;

namespace Semdis.InMemory.Partitioning;

/// <summary>The entries of one scope by tag, so removal by tag costs what it removes. Not thread-safe: the partition lock guards it.</summary>
internal sealed class TagIndex
{
    // Entries, not slots: a swap-remove moves an entry to another slot, and only the key index has to follow it.
    // A value is the CacheEntry itself while it is the only one with the tag, and a HashSet<CacheEntry> once there are more:
    // many tags belong to one entry (each source of an answer is a tag), and a set for each would cost more than the tag.
    // Unset until the first entry with a tag, so a scope without tags pays nothing.
    private Dictionary<string, object>? _entriesByTag;

    /// <summary>Adds an entry under each of its tags.</summary>
    public void Add(CacheEntry entry)
    {
        foreach (string tag in entry.TagArray)
        {
            _entriesByTag ??= new(StringComparer.Ordinal);
            ref object? tagged = ref CollectionsMarshal.GetValueRefOrAddDefault(_entriesByTag, tag, out _);
            switch (tagged)
            {
                case null:
                    tagged = entry;
                    break;
                case HashSet<CacheEntry> several:
                    several.Add(entry);
                    break;
                default:
                    tagged = new HashSet<CacheEntry> { (CacheEntry)tagged, entry };
                    break;
            }
        }
    }

    /// <summary>Removes an entry from each of its tags, and drops a tag that no entry has any more.</summary>
    public void Remove(CacheEntry entry)
    {
        foreach (string tag in entry.TagArray)
        {
            object? tagged = Find(tag);
            bool isLast = tagged is HashSet<CacheEntry> several
                ? several.Remove(entry) && several.Count == 0
                : ReferenceEquals(tagged, entry);
            if (isLast)
            {
                _entriesByTag!.Remove(tag);
            }
        }
    }

    /// <summary>Gets the entries that have <paramref name="tag"/>, as a copy, so the caller can remove them one by one.</summary>
    public CacheEntry[] EntriesWith(string tag) => Find(tag) switch
    {
        null => [],
        HashSet<CacheEntry> several => [.. several],
        object only => [(CacheEntry)only],
    };

    /// <summary>Forgets every entry.</summary>
    public void Clear() => _entriesByTag = null;

    /// <summary>Checks that the index holds exactly the tags of <paramref name="entries"/>. For tests.</summary>
    public bool Matches(List<CacheEntry> entries)
    {
        var expected = new TagIndex();
        foreach (CacheEntry entry in entries)
        {
            expected.Add(entry);
        }

        foreach ((string tag, _) in expected._entriesByTag ?? new(StringComparer.Ordinal))
        {
            if (!new HashSet<CacheEntry>(expected.EntriesWith(tag)).SetEquals(EntriesWith(tag)))
            {
                return false;
            }
        }

        return (_entriesByTag?.Count ?? 0) == (expected._entriesByTag?.Count ?? 0);
    }

    private object? Find(string tag) => _entriesByTag?.GetValueOrDefault(tag);
}
