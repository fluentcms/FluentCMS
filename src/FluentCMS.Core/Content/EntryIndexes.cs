using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentCMS.Core.Schema;
using FluentCMS.Core.Schema.FieldTypes;
using FluentCMS.Core.Storage;
using FluentCMS.Core.Storage.Entities;
using FluentCMS.Schema;
using Microsoft.EntityFrameworkCore;

namespace FluentCMS.Core.Content;

// A leaf of a document type whose values are kept in rows beside data. Key is what the rows name it by. IndexForm says in what
// form they are, so that rows filled under another form are never taken for those of this one; null is no index rows. Every
// one of them that is unique has unique rows too, and UniqueForm is null where nothing keeps track of whether they are whole.
internal sealed record IndexedField(StoredField Stored, string Key, string? IndexForm, string? UniqueForm)
{
    public bool IsText { get; } = IndexedFields.TypeOf(Stored) == typeof(string) || IndexedFields.TypeOf(Stored) == typeof(decimal);

    // Its rows may hold the beginning of a longer text. A field with a maximum length may have had none before.
    public bool MayBeCut { get; } = IndexedFields.TypeOf(Stored) == typeof(string) && Stored.Field.FieldType != FieldTypeNames.Select;
}

internal static class IndexedFields
{
    private const string UniquePrefix = "unique:";

    private static readonly ConditionalWeakTable<SchemaModel, ConcurrentDictionary<SchemaType, IndexedField[]>> Computed = new();

    // None for a type with tables, whose columns have indexes of their own. A unique field has index rows too, since every
    // write looks for its value among the drafts.
    public static IReadOnlyList<IndexedField> Of(SchemaModel schema, SchemaType type) => type.Storage != SchemaStorage.Document
        ? []
        : Computed.GetValue(schema, static _ => new ConcurrentDictionary<SchemaType, IndexedField[]>())
            .GetOrAdd(type, static (type, schema) =>
            [
                .. FieldStorage.Of(schema, type)
                    .Where(stored => stored.Kind == FieldStorageKind.Column && (stored.Field.Indexed || stored.Field.Unique))
                    .Select(Of),
            ], schema);

    public static IndexedField? Find(SchemaModel schema, SchemaType type, StoredField stored) =>
        Of(schema, type).FirstOrDefault(field => field.Stored.ReferencePath == stored.ReferencePath);

    public static List<string> FormsOf(SchemaModel schema, SchemaType type) =>
        [.. Of(schema, type).SelectMany(field => new[] { field.IndexForm, field.UniqueForm }).OfType<string>().Order(StringComparer.Ordinal)];

    public static string FieldIdOf(string form)
    {
        var key = form.StartsWith(UniquePrefix, StringComparison.Ordinal) ? form[UniquePrefix.Length..] : form;
        return key[..key.IndexOf(':', StringComparison.Ordinal)].Split('.')[^1];
    }

    public static Type TypeOf(StoredField stored) => Nullable.GetUnderlyingType(stored.ClrType!) ?? stored.ClrType!;

    private static IndexedField Of(StoredField stored)
    {
        var key = KeyOf(stored);

        // The fields of a host's component change with its code, which no version of the definitions tells, and an instance of
        // the build before leaves entries without the rows. So they are read from data alone.
        if (stored.Field.Id is null)
        {
            return new IndexedField(stored, key, null, null);
        }

        var form = $"{key}:{stored.Field.FieldType}{(stored.Required ? ":required" : "")}{(stored.Localized ? ":localized" : "")}";
        return new IndexedField(stored, key, form, stored.Field.Unique ? UniquePrefix + form : null);
    }

    // The names of the fields of a host's component can make the path longer than the column. The ids in front of them stay,
    // since a deletion for good finds the rows by them.
    private static string KeyOf(StoredField stored)
    {
        if (stored.ReferencePath.Length <= StorageNames.NameLength)
        {
            return stored.ReferencePath;
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(stored.ReferencePath)))[..16];
        return string.Join('.', stored.Keys.TakeWhile(SchemaIds.IsValid).Append(hash));
    }
}

// How much of a text its index row holds. Rows with equal cut texts are in the order of data. One that was cut a character
// earlier, to keep a surrogate pair whole, may come before texts that data has it after, so with one there a sort asks data.
internal enum KeptText
{
    Whole = 0,
    Cut = 1,
    Split = 2,
}

// The values of a leaf as cms__entry_index and cms__entry_unique have them (decision record 0017).
internal static class IndexedValues
{
    // Text of this length or longer may be cut in a row, so a comparison with it asks data.
    public const int CutLength = EntryIndexRow.TextLength - 1;

    private const int HashLength = 64;

    public static IEnumerable<EntryIndexRow> IndexRows(SchemaType type, IReadOnlyList<IndexedField> fields, Guid id, Guid? site, short state, string? locale, Func<StoredField, object?> valueOf)
    {
        foreach (var field in fields.Where(field => field.IndexForm is not null && field.Stored.Localized == locale is not null))
        {
            var value = valueOf(field.Stored);
            var row = new EntryIndexRow
            {
                DocumentId = id,
                State = state,
                Locale = locale ?? "",
                Field = field.Key,
                Type = type.Name,
                SiteId = site ?? Guid.Empty,
                HasValue = value is null ? (short)0 : (short)1,
            };
            if (!field.IsText)
            {
                row.NumberValue = value is null ? 0 : Number(value);
            }
            else
            {
                var text = value is null ? "" : (string)DocumentCodec.InData(value);
                row.TextValue = Kept(text);

                // A mark that a sort finds by the index on number_value.
                var cut = KeptOf(text);
                row.NumberValue = cut == KeptText.Whole ? null : (long)cut;
            }

            yield return row;
        }
    }

    public static IEnumerable<EntryUniqueRow> UniqueRows(SchemaType type, IReadOnlyList<IndexedField> fields, Guid id, Guid? site, string? locale, Func<StoredField, object?> valueOf, bool ignoresTrailingSpaces)
    {
        foreach (var field in fields.Where(field => field.Stored.Field.Unique && field.Stored.Localized == locale is not null))
        {
            if (valueOf(field.Stored) is { } value)
            {
                yield return new EntryUniqueRow { DocumentId = id, Locale = locale ?? "", Field = field.Key, Type = type.Name, SiteId = site ?? Guid.Empty, Value = Unique(value, ignoresTrailingSpaces) };
            }
        }
    }

    public static long Number(object value) => value switch
    {
        bool flag => flag ? 1 : 0,
        DateOnly day => day.ToDateTime(TimeOnly.MinValue).Ticks,
        DateTimeOffset moment => StorageConventions.ToMicroseconds(moment.ToUniversalTime()).UtcTicks,
        _ => (long)value,
    };

    // A value in the form of data, such as one of a cursor, as the column of the index row has it.
    public static object OfStored(IndexedField field, object value) => field.IsText
        ? Kept((string)value)
        : Number(value is string text ? DocumentCodec.OfText(text, IndexedFields.TypeOf(field.Stored))! : value);

    public static string Kept(string text) => text.Length <= EntryIndexRow.TextLength ? text : Start(text, EntryIndexRow.TextLength);

    public static KeptText KeptOf(string text) => text.Length <= EntryIndexRow.TextLength ? KeptText.Whole : Kept(text).Length == EntryIndexRow.TextLength ? KeptText.Cut : KeptText.Split;

    // Two values are one when the database takes their texts for equal, and a hash tells spaces at the end that it does not.
    public static string Unique(object value, bool ignoresTrailingSpaces)
    {
        var text = DocumentCodec.InData(value) switch
        {
            string stored => stored,
            bool flag => flag ? "true" : "false",
            var other => Convert.ToString(other, CultureInfo.InvariantCulture)!,
        };
        text = ignoresTrailingSpaces ? text.TrimEnd(' ') : text;
        return text.Length <= EntryUniqueRow.ValueLength
            ? text
            : $"{Start(text, EntryUniqueRow.ValueLength - HashLength - 1)}:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))}";
    }

    private static string Start(string text, int length) => text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
}

// What is kept of one type: the forms its fields ask for, those whose rows are whole, and the version of the definitions
// since which it asks for these. A job that began with an older version may have missed entries.
internal sealed record TypeIndexes(string Name, IReadOnlyList<string> Wanted, IReadOnlyList<string> Filled, long Since);

// By the id of the type. It is the text of a second row of cms__schema_source, so that it changes with the definitions in one
// transaction, and without a new version of them when a job is done.
internal sealed class IndexState(IReadOnlyDictionary<string, TypeIndexes> types, long version = 0)
{
    public static readonly IndexState None = new(new Dictionary<string, TypeIndexes>());

    public static IndexState Parse(string? json, long version = 0) => json is null ? None : new(JsonSerializer.Deserialize<Dictionary<string, TypeIndexes>>(json)!, version);

    // That of the row it was read from, or 0.
    public long Version => version;

    public string Write() => JsonSerializer.Serialize(new SortedDictionary<string, TypeIndexes>(types.ToDictionary(), StringComparer.Ordinal));

    public bool Holds(SchemaType type, string? form) => form is not null && type.Id is { } id && types.TryGetValue(id, out var one) && one.Filled.Contains(form);

    // Another instance stops writing the rows of a field as soon as it has a change that takes the mark away, and this one may
    // not have followed yet. Then its state says nothing of the rows any more.
    public async Task<bool> IsLatestAsync(CmsDbContext context, CancellationToken cancellationToken) =>
        version == 0 || await context.Set<SchemaSourceRow>().AnyAsync(row => row.Name == RuntimeSchemaKeeper.IndexSource && row.Version == version, cancellationToken);

    public long SinceOf(string typeId) => types.GetValueOrDefault(typeId)?.Since ?? 0;

    // The fields whose rows are not whole yet.
    public IReadOnlyList<string> Building() =>
        [.. types.Values.SelectMany(one => one.Wanted.Except(one.Filled)).Select(IndexedFields.FieldIdOf).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    // The state under a model that is about to take force, and the types whose rows a job has to bring in line. A type of
    // startsEmpty is new and has no entries, so nothing is missing.
    public (IndexState State, IReadOnlyList<string> Changed) Under(SchemaModel schema, long version, IReadOnlySet<string> startsEmpty)
    {
        var model = SchemaModelFactory.WithRetiredTypes(schema);
        Dictionary<string, TypeIndexes> next = [];
        List<string> changed = [];
        foreach (var type in model.ContentTypes.Where(type => type is { Storage: SchemaStorage.Document, Id: not null, Purging: false }))
        {
            var wanted = IndexedFields.FormsOf(model, type);
            var had = types.GetValueOrDefault(type.Id!);
            if (had is null && wanted.Count == 0)
            {
                continue;
            }

            if (had is not null && had.Name == type.Name && had.Wanted.SequenceEqual(wanted))
            {
                next[type.Id!] = had;
                continue;
            }

            if (startsEmpty.Contains(type.Id!))
            {
                next[type.Id!] = new TypeIndexes(type.Name, wanted, wanted, version);
                continue;
            }

            // Entries may be stored under the new name already, written before the type was renamed from it.
            next[type.Id!] = new TypeIndexes(type.Name, wanted, had?.Name == type.Name ? [.. had.Filled.Intersect(wanted)] : [], version);
            changed.Add(type.Id!);
        }

        return (new IndexState(next), changed);
    }

    public IEnumerable<string> Unfilled() => types.Where(pair => pair.Value.Wanted.Except(pair.Value.Filled).Any()).Select(pair => pair.Key);

    // Null when a change came since the job began, which has a job of its own.
    public IndexState? WithFilled(string typeId, long version, IEnumerable<string> forms) =>
        !types.TryGetValue(typeId, out var one) || one.Since > version
            ? null
            : new IndexState(new Dictionary<string, TypeIndexes>(types) { [typeId] = one with { Filled = [.. one.Wanted.Where(form => one.Filled.Contains(form) || forms.Contains(form))] } });
}

// The state this instance goes by, which RuntimeSchemaKeeper keeps in step with the database.
internal sealed class EntryIndexes
{
    private IndexState _current = IndexState.None;

    public IndexState Current => Volatile.Read(ref _current);

    public void Use(IndexState state) => Volatile.Write(ref _current, state);
}
