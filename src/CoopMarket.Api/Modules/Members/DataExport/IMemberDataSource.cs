using System.Text.Json;
using System.Text.Json.Serialization;

namespace CoopMarket.Api.Modules.Members.DataExport;

/// <summary>
///     A module's part of the copy of their data that a member can download. It holds what the member can see on the site,
///     and nothing about anyone they had no dealings with. It never says who reported or blocked them.
/// </summary>
internal interface IMemberDataSource
{
    Task<PendingExportSections> CollectAsync(ExportedMember member, CancellationToken cancellationToken);
}

/// <summary>A module's collected data, waiting only for the member names it refers to before its sections are built.</summary>
internal sealed class PendingExportSections(
    IReadOnlyCollection<Guid> memberIds, Func<ExportedNames, IReadOnlyList<ExportSection>> build)
{
    public IReadOnlyCollection<Guid> MemberIds { get; } = memberIds;

    public IReadOnlyList<ExportSection> Build(ExportedNames names) => build(names);

    public static PendingExportSections Ready(IReadOnlyList<ExportSection> sections) => new([], _ => sections);
}

/// <param name="Id">The profile.</param>
/// <param name="AccountId">The account on the sign-in server.</param>
internal sealed record ExportedMember(Guid Id, string AccountId);

/// <param name="Key">Its name in the JSON file.</param>
/// <param name="Title">Its heading on the page.</param>
/// <param name="Content">
///     A record or a list of records. Both files are made from it, so the names of its properties are read by people too:
///     <c>SentAt</c> becomes <c>sentAt</c> in the JSON file and "Sent at" on the page.
/// </param>
internal sealed record ExportSection(string Key, string Title, object Content);

/// <summary>A photo in the copy. Its content is read only when it is its turn, so that they are never all in memory.</summary>
/// <param name="id">The photo.</param>
/// <param name="read">Reads the JPEG file, or null when it was deleted meanwhile.</param>
[JsonConverter(typeof(PathConverter))]
internal sealed class ExportPhoto(Guid id, Func<CancellationToken, Task<byte[]?>> read)
{
    /// <summary>Where it is in the ZIP file.</summary>
    public string Path { get; } = $"photos/{id}.jpg";

    public Task<byte[]?> ReadAsync(CancellationToken cancellationToken) => read(cancellationToken);

    private sealed class PathConverter : JsonConverter<ExportPhoto>
    {
        public override ExportPhoto Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, ExportPhoto value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Path);
    }
}

/// <summary>Names the members in a copy.</summary>
/// <param name="ownId">Whose copy it is.</param>
/// <param name="names">The names that the others chose to show.</param>
internal sealed class ExportedNames(Guid ownId, IReadOnlyDictionary<Guid, string> names)
{
    public string this[Guid memberId] => memberId == ownId ? "You" : names.GetValueOrDefault(memberId, "A former member");
}

internal static class ExportedNamesExtensions
{
    public static async Task<ExportedNames> FindExportedNamesAsync(
        this IMemberDirectory members, ExportedMember member, IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        Guid[] otherIds = [.. ids.Where(id => id != member.Id).Distinct()];
        IReadOnlyDictionary<Guid, string> names = otherIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await members.FindNamesAsync(otherIds, cancellationToken);
        return new ExportedNames(member.Id, names);
    }
}
