using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Cis.Books.Epub;

/// <summary>
/// Reads a book's XML documents into trees: without their document types, which it neither loads nor processes (an
/// internal subset included), so nothing expands but the characters entities stand for.
/// </summary>
/// <remarks>
/// A book's XHTML often uses the entities XHTML 1.0's DTD declares (<c>&amp;nbsp;</c>, <c>&amp;mdash;</c>) whatever document
/// type it names, or none. An XML reader that ignores the DTD fails on them, so the document is read with one that
/// reports a reference it can't resolve as a node, and the reference is looked up in <see cref="XhtmlEntities"/>, made
/// from that DTD's entity sets. A name that isn't there (one a book declares itself) reads as nothing.
/// </remarks>
internal static class BookXml
{
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    /// <summary>The document in <paramref name="bytes"/> (from <paramref name="path"/> in the book), no deeper than <see cref="EpubBook.MaxXmlDepth"/>.</summary>
    public static XDocument Load(byte[] bytes, string path)
    {
        try
        {
            using var reader = new XmlTextReader(new MemoryStream(bytes, writable: false))
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                // Character references are expanded; references to other entities are reported, not resolved.
                EntityHandling = EntityHandling.ExpandCharEntities,
                // Line ends and attribute values normalized, and characters checked, as XmlReader.Create does.
                Normalization = true,
                WhitespaceHandling = WhitespaceHandling.All,
            };
            var document = new XDocument();
            XContainer parent = document;
            // Text is gathered here and added once a node of another kind comes: adding to a text node a piece at a
            // time would copy it each time.
            var text = new StringBuilder();
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        // Walking the tree recurses, and a stack overflow ends the process: depth is checked as it is read.
                        if (reader.Depth > EpubBook.MaxXmlDepth) throw new InvalidBookException($"'{path}' nests elements deeper than {EpubBook.MaxXmlDepth}.");
                        Flush(parent, text);
                        var element = new XElement(XName.Get(reader.LocalName, reader.NamespaceURI));
                        var isEmpty = reader.IsEmptyElement;
                        ReadAttributes(reader, element, text);
                        parent.Add(element);
                        if (!isEmpty) parent = element;
                        break;
                    case XmlNodeType.EndElement:
                        Flush(parent, text);
                        parent = parent.Parent ?? (XContainer)document;
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        // A document holds no text outside its root element.
                        if (parent is XElement) text.Append(reader.Value);
                        break;
                    case XmlNodeType.EntityReference:
                        if (parent is XElement && XhtmlEntities.Find(reader.Name) is { } character) text.Append(character);
                        break;
                }
            }
            if (document.Root is null) throw new InvalidBookException($"'{path}' has no root element.");
            return document;
        }
        catch (XmlException ex)
        {
            throw new InvalidBookException($"'{path}' isn't well-formed XML: {ex.Message}", ex);
        }
    }

    private static void Flush(XContainer parent, StringBuilder text)
    {
        if (text.Length == 0) return;
        parent.Add(new XText(text.ToString()));
        text.Clear();
    }

    /// <summary>Adds the attributes of the element <paramref name="reader"/> is on to <paramref name="element"/>, leaving out namespace declarations (names carry their namespaces).</summary>
    private static void ReadAttributes(XmlTextReader reader, XElement element, StringBuilder value)
    {
        while (reader.MoveToNextAttribute())
        {
            if (reader.NamespaceURI == XmlnsNamespace) continue;
            var name = XName.Get(reader.LocalName, reader.NamespaceURI);
            value.Clear();
            while (reader.ReadAttributeValue())
            {
                if (reader.NodeType == XmlNodeType.EntityReference)
                {
                    if (XhtmlEntities.Find(reader.Name) is { } character) value.Append(character);
                }
                else
                {
                    value.Append(reader.Value);
                }
            }
            element.Add(new XAttribute(name, value.ToString()));
        }
        value.Clear();
        reader.MoveToElement();
    }
}
