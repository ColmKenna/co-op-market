using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using CoopMarket.Api.Places;

namespace CoopMarket.Api.Modules.Members.DataExport;

/// <summary>Writes the copy as a page that opens in any browser without a connection. It runs no scripts.</summary>
internal sealed partial class DataExportPage
{
    private const string Start =
        """
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Your coop-market data</title>
        <style>
        body { font: 1rem/1.5 system-ui, sans-serif; max-width: 50rem; margin: 0 auto; padding: 1rem; color: #1a1a1a; background: #fff; }
        section { border-top: 1px solid #767676; margin-top: 2rem; }
        section > ul, dd > ul { list-style: none; padding: 0; margin: 0; }
        section li + li { border-top: 1px solid #ccc; margin-top: .75rem; padding-top: .75rem; }
        dl { display: grid; grid-template-columns: minmax(7rem, 11rem) 1fr; gap: .25rem 1rem; margin: 0; }
        dt { color: #555; }
        dd { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
        dd > ul, dd > dl { white-space: normal; }
        img { max-width: 100%; max-height: 20rem; display: block; margin: .25rem 0; }
        @media (max-width: 40rem) { dl { display: block; } dd { margin: 0 0 .5rem 1rem; } }
        </style>
        </head>
        <body>
        """;

    private readonly StringBuilder _html = new(Start);

    /// <summary>Every photo that the page shows.</summary>
    public List<ExportPhoto> Photos { get; } = [];

    /// <param name="exportedAt">When the copy was made.</param>
    /// <param name="sections">What it holds.</param>
    /// <param name="contactEmail">Where to ask about what is left out.</param>
    public string Write(DateTimeOffset exportedAt, IReadOnlyList<ExportSection> sections, string contactEmail)
    {
        _html.Append("<h1>Your coop-market data</h1><p>Made on ").Append(Describe(exportedAt))
            .Append(". Times are Irish time.</p>")
            .Append("<p>Keep this copy safe. It also holds what other members wrote to you.</p>")
            .Append("<p>The file <code>").Append(DataExporter.JsonName)
            .Append("</code> next to this page holds the same data in a form that other services can read.</p>")
            .Append("<h2>What this copy leaves out</h2><ul>");
        foreach (string left in LeftOut)
            _html.Append("<li>").Append(Encode(left)).Append("</li>");
        _html.Append("</ul><p>If you have a question about any of this, write to ").Append(Encode(contactEmail)).Append(".</p>")
            .Append("<nav><h2>What it holds</h2><ul>");
        foreach (ExportSection section in sections)
            _html.Append(CultureInfo.InvariantCulture, $"<li><a href=\"#{section.Key}\">{Encode(section.Title)}</a></li>");
        _html.Append("</ul></nav>");

        foreach (ExportSection section in sections)
        {
            _html.Append(CultureInfo.InvariantCulture, $"<section id=\"{section.Key}\"><h2>{Encode(section.Title)}</h2>");
            WriteValue(section.Content);
            _html.Append("</section>\n");
        }

        return _html.Append("</body></html>").ToString();
    }

    /// <summary>What someone could miss. Naming the members concerned could harm them, so a person has to weigh each request.</summary>
    private static readonly string[] LeftOut =
    [
        "Who reported you, and reports about you that we didn't act on",
        "Whether another member or a seller blocked you",
        "Private notes of the people who run coop-market, and which of them dealt with something",
        "Our security records, such as when you tried to open a page without permission",
        "Photos you sent to get verified that still wait for a check. We delete them within 30 days",
        "What members who have left wrote to you, because it is deleted",
        "Your password, which nobody can read"
    ];

    private void WriteValue(object value)
    {
        switch (value)
        {
            case ExportPhoto photo:
                Photos.Add(photo);
                _html.Append(CultureInfo.InvariantCulture, $"<img src=\"{photo.Path}\" alt=\"Photo\" loading=\"lazy\">");
                break;
            case IEnumerable list and not string:
                WriteList(list);
                break;
            default:
                if (DescribeSimple(value) is { } text)
                    _html.Append(Encode(text));
                else
                    WriteRecord(value);
                break;
        }
    }

    private void WriteList(IEnumerable list)
    {
        object[] items = [.. list.Cast<object>()];
        if (items.Length == 0)
        {
            _html.Append("None");
            return;
        }

        _html.Append("<ul>");
        foreach (object item in items)
        {
            _html.Append("<li>");
            WriteValue(item);
            _html.Append("</li>");
        }

        _html.Append("</ul>");
    }

    private void WriteRecord(object record)
    {
        _html.Append("<dl>");
        foreach (PropertyInfo property in record.GetType().GetProperties())
        {
            if (property.GetValue(record) is not { } value || value is "" || value is ICollection { Count: 0 })
                continue;

            _html.Append("<dt>").Append(Encode(ToWords(property.Name))).Append("</dt><dd>");
            WriteValue(value);
            _html.Append("</dd>");
        }

        _html.Append("</dl>");
    }

    /// <returns>The value in words, or null for a record.</returns>
    private static string? DescribeSimple(object value) =>
        value switch
        {
            string text => text,
            bool isTrue => isTrue ? "Yes" : "No",
            DateTimeOffset time => Describe(time),
            DateOnly day => day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture),
            TimeOnly time => time.ToString("HH:mm", CultureInfo.InvariantCulture),
            Enum name => ToWords(name.ToString()),
            decimal amount => amount.ToString("0.00", CultureInfo.InvariantCulture),
            int number => number.ToString(CultureInfo.InvariantCulture),
            _ => null
        };

    private static string Describe(DateTimeOffset time) =>
        Ireland.At(time).ToString("d MMMM yyyy 'at' HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Such as "Sent at" for <c>SentAt</c>.</summary>
    private static string ToWords(string name) =>
        char.ToUpperInvariant(name[0]) + InnerCapital().Replace(name[1..], capital => " " + capital.Value.ToLowerInvariant());

    private static string Encode(string text) => HtmlEncoder.Default.Encode(text);

    [GeneratedRegex("[A-Z]")]
    private static partial Regex InnerCapital();
}
