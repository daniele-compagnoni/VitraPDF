using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace VitraPdf.Core;

/// <summary>
/// The XML form of a document's metadata. The same facts are also kept in the information
/// dictionary; this reads and writes those, and leaves everything else in the packet as it was.
/// </summary>
public static class Xmp
{
    private static readonly XNamespace X = "adobe:ns:meta/", Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#",
        Dc = "http://purl.org/dc/elements/1.1/", Pdf = "http://ns.adobe.com/pdf/1.3/", Basic = "http://ns.adobe.com/xap/1.0/";

    private enum Shape { Plain, Alternatives, Sequence }

    private static readonly (string Key, XName Name, Shape Shape)[] Shared =
    [
        ("Title", Dc + "title", Shape.Alternatives),
        ("Author", Dc + "creator", Shape.Sequence),
        ("Subject", Dc + "description", Shape.Alternatives),
        ("Keywords", Pdf + "Keywords", Shape.Plain),
        ("Creator", Basic + "CreatorTool", Shape.Plain),
        ("Producer", Pdf + "Producer", Shape.Plain),
        ("CreationDate", Basic + "CreateDate", Shape.Plain),
        ("ModDate", Basic + "ModifyDate", Shape.Plain),
    ];

    /// <returns>What is wrong with the packet, or null when it can be used.</returns>
    public static string? Problem(string xml)
    {
        try
        {
            var document = Parse(xml);
            return document.Descendants(Rdf + "RDF").Any() ? null : "There is no rdf:RDF element.";
        }
        catch (XmlException error)
        {
            return error.Message;
        }
    }

    /// <summary>The entries the packet has a say on, in the form the information dictionary uses.</summary>
    public static IReadOnlyDictionary<string, string> Read(string xml)
    {
        var found = new Dictionary<string, string>();
        XDocument document;
        try
        {
            document = Parse(xml);
        }
        catch (XmlException)
        {
            return found;
        }

        foreach (var description in document.Descendants(Rdf + "Description"))
            foreach (var (key, name, shape) in Shared)
            {
                // A simple property may be written as an attribute of the description.
                string? value = description.Attribute(name)?.Value;
                if (description.Element(name) is { } element)
                {
                    var items = element.Descendants(Rdf + "li").Select(li => li.Value).ToArray();
                    value = items.Length == 0 ? element.Value
                        : shape == Shape.Sequence ? string.Join("; ", items)
                        : element.Descendants(Rdf + "li").FirstOrDefault(li => li.Attribute(XNamespace.Xml + "lang")?.Value == "x-default")?.Value ?? items[0];
                }
                if (value is null) continue;
                if (key.EndsWith("Date", StringComparison.Ordinal) && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, out var date))
                    value = PdfDate.Format(date);
                found[key] = value;
            }
        return found;
    }

    /// <returns>Standard entries on which the packet and the properties disagree.</returns>
    public static IReadOnlyList<string> Disagreements(DocumentProperties properties)
    {
        if (properties.Xmp is null) return [];
        var xmp = Read(properties.Xmp);
        return Shared.Select(s => s.Key).Where(key => !Same(key, properties[key], xmp.GetValueOrDefault(key, ""))).ToArray();
    }

    private static bool Same(string key, string info, string xmp)
    {
        if (info == xmp) return true;
        return key.EndsWith("Date", StringComparison.Ordinal) && PdfDate.Parse(info) is { } a && PdfDate.Parse(xmp) is { } b && a == b;
    }

    /// <summary>The packet, made if need be, saying the same as the information dictionary.</summary>
    /// <param name="only">Change this entry alone, leaving any other disagreement for the reader to settle.</param>
    public static string Match(string? xml, DocumentProperties properties, string? only = null)
    {
        XDocument document;
        try
        {
            document = xml is null || Problem(xml) is not null ? New() : Parse(xml);
        }
        catch (XmlException)
        {
            document = New();
        }
        var rdf = document.Descendants(Rdf + "RDF").First();

        foreach (var (key, name, shape) in Shared)
        {
            if (only is not null && key != only) continue;
            var value = properties[key];
            if (key.EndsWith("Date", StringComparison.Ordinal) && PdfDate.Parse(value) is { } date)
                value = date.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

            foreach (var description in rdf.Elements(Rdf + "Description"))
            {
                description.Attribute(name)?.Remove();
                description.Elements(name).Remove();
            }
            if (value.Length == 0) continue;

            var target = rdf.Elements(Rdf + "Description").FirstOrDefault();
            if (target is null) rdf.Add(target = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", "")));
            object content = shape switch
            {
                Shape.Alternatives => new XElement(Rdf + "Alt",
                    new XElement(Rdf + "li", new XAttribute(XNamespace.Xml + "lang", "x-default"), value)),
                Shape.Sequence => new XElement(Rdf + "Seq", new XElement(Rdf + "li", value)),
                _ => value,
            };
            target.Add(new XElement(name, content));
        }
        return Write(document);
    }

    private static XDocument New() => new(
        new XProcessingInstruction("xpacket", "begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\""),
        new XElement(X + "xmpmeta", new XAttribute(XNamespace.Xmlns + "x", X),
            new XElement(Rdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", Rdf),
                new XElement(Rdf + "Description", new XAttribute(Rdf + "about", ""),
                    new XAttribute(XNamespace.Xmlns + "dc", Dc), new XAttribute(XNamespace.Xmlns + "pdf", Pdf),
                    new XAttribute(XNamespace.Xmlns + "xmp", Basic)))),
        new XProcessingInstruction("xpacket", "end=\"w\""));

    /// <summary>No document type is allowed, so a packet cannot make the parser fetch or expand anything.</summary>
    private static XDocument Parse(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml.TrimStart('﻿')),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8_000_000 });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static string Write(XDocument document)
    {
        var text = new System.Text.StringBuilder();
        var settings = new XmlWriterSettings { OmitXmlDeclaration = true, Indent = true, ConformanceLevel = ConformanceLevel.Fragment };
        using (var writer = XmlWriter.Create(text, settings))
            foreach (var node in document.Nodes().Where(n => n is not XText))
                node.WriteTo(writer);
        return text.ToString();
    }
}
