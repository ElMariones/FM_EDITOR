using FMOpenEditor.Core.Definitions;
using FMOpenEditor.Core.Memory;
using FMOpenEditor.Core.Model;

namespace FMOpenEditor.Core.Data;

public sealed partial class LiveDatabase
{
    private const int MaxEntries = 256;

    /// <summary>
    /// The entry of <paramref name="list"/> that <paramref name="entry"/> picks for the record at
    /// <paramref name="recordBase"/>, or null: by position, or the <see cref="ListEntryDef.Occurrence"/>-th
    /// whose key matches.
    /// </summary>
    private (nint Begin, nint End, nint Entry)? FindEntry(nint recordBase, nint list, ListEntryDef entry)
    {
        var begin = _memory.ReadPointer(list);
        var end = _memory.ReadPointer(list + 8);
        if (begin == 0 || end <= begin || (end - begin) % entry.Stride != 0 || (end - begin) / entry.Stride > MaxEntries)
            return null;
        if (entry.Index is { } index)
            return index >= 0 && index < (end - begin) / entry.Stride ? (begin, end, begin + index * entry.Stride) : null;

        var keyAt = (nint)GameDefinition.ParseOffset(entry.KeyOffset);
        Func<nint, bool> matches;
        if (entry.KeyPath is { } keyPath)
        {
            // The key is a pointer: the record itself, or a record it links to (a club's first team).
            if (Follow(recordBase, keyPath) is not { } target) return null;
            matches = e => _memory.ReadPointer(e + keyAt) == target;
        }
        else matches = e => (long)ReadNumber(e + keyAt, entry.KeyType) == entry.Key;

        var skip = entry.Occurrence;
        for (var e = begin; e < end; e += entry.Stride)
            if (matches(e) && skip-- == 0) return (begin, end, e);
        return null;
    }

    private object? ReadEntry(nint recordBase, nint list, FieldDef field, ListEntryDef entry, ValueKind kind)
    {
        if (FindEntry(recordBase, list, entry) is not { } found) return null;
        var valueAt = found.Entry + (nint)GameDefinition.ParseOffset(entry.ValueOffset);
        if (field.Type == FieldType.EntityPtr)
            return _byAddress.TryGetValue(_memory.ReadPointer(valueAt), out var e) ? e.Id : null;
        var raw = (long)ReadNumber(valueAt, field.Type);
        if (entry.NoValue is { } none && raw == none) return null;
        var shown = Math.Round(raw / field.Scale);
        return kind == ValueKind.Money ? (object)(long)shown : (int)shown;
    }

    private void WriteEntry(nint recordBase, nint list, FieldDef field, ListEntryDef entry, PropertyDef prop, object? value)
    {
        var found = FindEntry(recordBase, list, entry);
        if (IsRemoval(value))
        {
            if (found is not { } f) return;
            // Take the entry out: the ones after it move up, and the list ends one entry earlier.
            var tail = (int)(f.End - f.Entry - entry.Stride);
            if (tail > 0) Put(f.Entry, _memory.ReadBytes(f.Entry + entry.Stride, tail));
            Put(f.End - entry.Stride, new byte[entry.Stride]);
            Put(list + 8, BitConverter.GetBytes((long)(f.End - entry.Stride)));
            return;
        }
        if (found is not { } at)
            throw new NotSupportedException(
                $"This record has no {prop.Label.ToLowerInvariant()} to change, and adding one needs room the game's list may not have.");
        var valueAt = at.Entry + (nint)GameDefinition.ParseOffset(entry.ValueOffset);
        if (field.Type == FieldType.EntityPtr)
        {
            var refKind = prop.RefKind ?? throw new InvalidDataException($"{prop.Key} has no reference kind.");
            var target = Find(refKind, (int)Values.ToDouble(value!))
                         ?? throw new NotSupportedException($"There is no such {refKind.ToString().ToLowerInvariant()} to link {prop.Label.ToLowerInvariant()} to.");
            Put(valueAt, BitConverter.GetBytes((long)target.Address));
            return;
        }
        WriteNumber(valueAt, field, Values.ToDouble(value!) * field.Scale);
    }

    /// <summary>Writing null or 0 to a list entry takes it out.</summary>
    private static bool IsRemoval(object? value) => value is null || Values.ToDouble(value) == 0;
}
