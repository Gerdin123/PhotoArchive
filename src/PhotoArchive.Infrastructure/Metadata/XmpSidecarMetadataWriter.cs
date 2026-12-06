using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using PhotoArchive.Core.Preprocessing;

namespace PhotoArchive.Infrastructure.Metadata;

public sealed class XmpSidecarMetadataWriter(bool requireTakenDate = true, bool overwrite = true, string? existingSidecarPath = null) : IMetadataWriter
{
    public async Task WriteAsync(MetadataWriteRequest request, CancellationToken cancellationToken = default)
    {
        if (requireTakenDate && request.TakenDate is null)
        {
            throw new InvalidOperationException("Taken date is required for metadata write-back.");
        }

        var sidecarPath = GetSidecarPath(request.FilePath);
        var directory = Path.GetDirectoryName(sidecarPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var timestamp = request.TakenDate?.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);
        var escapedTimestamp = SecurityElement.Escape(timestamp);
        var dateXml = request.TakenDate is null ? string.Empty : $$"""
                  <exif:DateTimeOriginal>{{escapedTimestamp}}</exif:DateTimeOriginal>
                  <xmp:CreateDate>{{escapedTimestamp}}</xmp:CreateDate>
                  <xmp:MetadataDate>{{escapedTimestamp}}</xmp:MetadataDate>
            """;
        var titleXml = string.IsNullOrWhiteSpace(request.Title)
            ? string.Empty
            : $$"""
                  <dc:title>
                    <rdf:Alt>
                      <rdf:li xml:lang="x-default">{{SecurityElement.Escape(request.Title.Trim())}}</rdf:li>
                    </rdf:Alt>
                  </dc:title>
            """;
        var tags = request.Tags?
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];
        var subjectXml = tags.Length == 0
            ? string.Empty
            : $$"""
                  <dc:subject>
                    <rdf:Bag>
            {{string.Join(Environment.NewLine, tags.Select(tag => $"          <rdf:li>{SecurityElement.Escape(tag)}</rdf:li>"))}}
                    </rdf:Bag>
                  </dc:subject>
            """;
        var content = $$"""
            <?xml version="1.0" encoding="UTF-8"?>
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
              <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
                <rdf:Description rdf:about=""
                    xmlns:exif="http://ns.adobe.com/exif/1.0/"
                    xmlns:dc="http://purl.org/dc/elements/1.1/"
                    xmlns:xmp="http://ns.adobe.com/xap/1.0/">
            {{dateXml}}
            {{titleXml}}
            {{subjectXml}}
                </rdf:Description>
              </rdf:RDF>
            </x:xmpmeta>
            """;

        if (existingSidecarPath is not null) content = MergeExisting(existingSidecarPath, content, request.TakenDate is not null);
        await using var output = new FileStream(sidecarPath, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var bytes = Encoding.UTF8.GetBytes(content);
        await output.WriteAsync(bytes, cancellationToken);
        output.Flush(flushToDisk: true);
    }

    public static string GetSidecarPath(string filePath)
    {
        return Path.ChangeExtension(filePath, ".xmp");
    }

    private static string MergeExisting(string path, string content, bool writesDate)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024 });
        var existing = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        XNamespace exif = "http://ns.adobe.com/exif/1.0/";
        XNamespace xmp = "http://ns.adobe.com/xap/1.0/";
        var graph = existing.Descendants(rdf + "RDF").SingleOrDefault()
            ?? throw new InvalidDataException("Existing sidecar is not a supported XMP document.");
        var descriptions = graph.Elements(rdf + "Description").Where(element => string.IsNullOrEmpty((string?)element.Attribute(rdf + "about"))).ToList();
        HashSet<XName> fields = [dc + "title", dc + "subject"];
        if (writesDate) fields.UnionWith([exif + "DateTimeOriginal", xmp + "CreateDate", xmp + "MetadataDate"]);
        foreach (var description in descriptions)
        {
            description.Attributes().Where(attribute => fields.Contains(attribute.Name)).Remove();
            description.Elements().Where(element => fields.Contains(element.Name)).Remove();
        }
        var target = descriptions.FirstOrDefault();
        if (target is null) { target = new XElement(rdf + "Description", new XAttribute(rdf + "about", string.Empty)); graph.Add(target); }
        target.Add(XDocument.Parse(content).Descendants(rdf + "Description").Single().Elements().Select(element => new XElement(element)));
        return existing.ToString(SaveOptions.DisableFormatting);
    }
}
