using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using CoopMarket.Api.Modules.Alerts;
using CoopMarket.Api.Modules.Alerts.Data;
using CoopMarket.Api.Modules.Members.Data;
using CoopMarket.Api.Places;
using Microsoft.Extensions.Options;

namespace CoopMarket.Api.Modules.Members.DataExport;

/// <summary>Makes the copy of their data that a member can download. Nothing is stored.</summary>
internal sealed class DataExporter(
    IEnumerable<IMemberDataSource> sources, IMemberDirectory members, MembersDbContext db,
    AlertSender<MembersDbContext> alerts, IOptions<SuspensionOptions> contact, TimeProvider clock)
{
    public const string PageName = "your-data.html";
    public const string JsonName = "your-data.json";
    public const string MissingName = "missing-photos.txt";

    /// <summary>The layout of the JSON file. Raise it when a name in it changes, so that others can tell.</summary>
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // Names such as Seán stay readable. The file is never part of a page.
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    /// <summary>
    ///     Collects everything but the photos, and tells the member that a copy was made. If any part fails, all of it
    ///     does, so that no copy has a gap.
    /// </summary>
    public async Task<PreparedExport> PrepareAsync(ExportedMember member, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        PendingExportSections[] collected = await Task.WhenAll(
            sources.Select(source => source.CollectAsync(member, cancellationToken)));
        ExportedNames names = await members.FindExportedNamesAsync(
            member, collected.SelectMany(part => part.MemberIds), cancellationToken);
        List<ExportSection> sections = [];
        foreach (PendingExportSections part in collected)
            sections.AddRange(part.Build(names));

        var page = new DataExportPage();
        string html = page.Write(now, sections, contact.Value.ContactEmail);
        var data = new Dictionary<string, object> { ["formatVersion"] = FormatVersion, ["exportedAt"] = now };
        foreach (ExportSection section in sections)
            data.Add(section.Key, section.Content);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(data, Json);

        // Saved before anything is sent, so that nobody can take a copy unnoticed.
        db.OutgoingAlerts.Add(new OutgoingAlert
        {
            MemberId = member.Id,
            Kind = AlertKind.DataDownloaded,
            SubjectId = member.Id,
            Title = "",
            CreatedAtUtc = now
        });
        await db.SaveChangesAsync(cancellationToken);
        await alerts.DeliverAsync(cancellationToken);
        return new PreparedExport(Ireland.At(now), html, json, page.Photos);
    }
}

/// <summary>A copy that is ready to be sent, apart from its photos.</summary>
internal sealed class PreparedExport(DateTimeOffset madeAt, string html, byte[] json, IReadOnlyList<ExportPhoto> photos)
{
    public string FileName { get; } = $"coop-market-data-{madeAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.zip";

    /// <summary>Sends the ZIP file as it is made, one photo at a time.</summary>
    public async Task WriteAsync(Stream output, CancellationToken cancellationToken)
    {
        await using ZipArchive zip = await ZipArchive.CreateAsync(
            output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken);
        await AddAsync(zip, DataExporter.PageName, Encoding.UTF8.GetBytes(html), CompressionLevel.Optimal, cancellationToken);
        await AddAsync(zip, DataExporter.JsonName, json, CompressionLevel.Optimal, cancellationToken);

        List<string> missing = [];
        foreach (ExportPhoto photo in photos)
            if (await photo.ReadAsync(cancellationToken) is { } content)
                await AddAsync(zip, photo.Path, content, CompressionLevel.NoCompression, cancellationToken);
            else
                missing.Add(photo.Path);

        if (missing.Count > 0)
            await AddAsync(
                zip, DataExporter.MissingName,
                Encoding.UTF8.GetBytes("These photos were deleted while the copy was made, or can no longer be read:\n" + string.Join('\n', missing)),
                CompressionLevel.Optimal, cancellationToken);
    }

    private async Task AddAsync(
        ZipArchive zip, string name, byte[] content, CompressionLevel compression, CancellationToken cancellationToken)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, compression);
        entry.LastWriteTime = madeAt;
        await using Stream stream = await entry.OpenAsync(cancellationToken);
        await stream.WriteAsync(content, cancellationToken);
    }
}

/// <summary>Lets each member make one copy at a time, because it reads a lot.</summary>
internal sealed class ExportTurns
{
    private readonly ConcurrentDictionary<Guid, bool> _running = new();

    /// <returns>Something to dispose when the copy is sent, or null when another one is still being made.</returns>
    public IDisposable? TryStart(Guid memberId) => _running.TryAdd(memberId, true) ? new Turn(this, memberId) : null;

    private sealed class Turn(ExportTurns turns, Guid memberId) : IDisposable
    {
        public void Dispose() => turns._running.TryRemove(memberId, out _);
    }
}
