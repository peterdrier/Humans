using System.Collections.Generic;

namespace Humans.Analyzers.Internal;

/// <summary>
/// The tags of one Razor view, read from its text. Not a Razor parser: enough to find elements and their
/// attributes, with a Razor expression inside an attribute value (<c>@(a ? "x" : "y")</c>) kept whole.
/// Comments and the bodies of <c>&lt;script&gt;</c> and <c>&lt;style&gt;</c> hold no tags.
/// </summary>
internal sealed class ViewMarkup
{
    private ViewMarkup(string text, List<ViewTag> tags, List<(int Start, int End)> styleBodies)
    {
        Text = text;
        Tags = tags;
        StyleBodies = styleBodies;
    }

    /// <summary>The view with comments blanked out; offsets match the file.</summary>
    public string Text { get; }

    public List<ViewTag> Tags { get; }

    /// <summary>The CSS inside each <c>&lt;style&gt;</c> element.</summary>
    public List<(int Start, int End)> StyleBodies { get; }

    public static ViewMarkup Parse(string source)
    {
        var text = source.ToCharArray();
        Blank(text, "@*", "*@");
        Blank(text, "<!--", "-->");
        var masked = new string(text);

        var styleBodies = new List<(int, int)>();
        var scan = masked.ToCharArray();
        BlankRawText(masked, scan, "script", null);
        BlankRawText(masked, scan, "style", styleBodies);

        return new ViewMarkup(masked, ReadTags(new string(scan)), styleBodies);
    }

    /// <summary>
    /// The text between a start tag and its end tag, same-name elements inside it skipped; the next end tag of the name
    /// when Razor branches leave them unbalanced, or null when there is none.
    /// </summary>
    public (int Start, int End)? Content(ViewTag start)
    {
        if (start.SelfClosing)
            return null;

        var depth = 0;
        int? firstEnd = null;
        for (var i = Tags.IndexOf(start) + 1; i < Tags.Count; i++)
        {
            var tag = Tags[i];
            if (!string.Equals(tag.Name, start.Name, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!tag.IsEnd)
            {
                if (!tag.SelfClosing)
                    depth++;
                continue;
            }

            if (depth == 0)
                return (start.End, tag.Start);

            depth--;
            firstEnd ??= tag.Start;
        }

        return firstEnd is { } end ? (start.End, end) : null;
    }

    private static void Blank(char[] text, string open, string close)
    {
        var s = new string(text);
        var at = 0;
        while ((at = s.IndexOf(open, at, StringComparison.Ordinal)) >= 0)
        {
            var end = s.IndexOf(close, at + open.Length, StringComparison.Ordinal);
            end = end < 0 ? s.Length : end + close.Length;
            for (var i = at; i < end; i++)
            {
                if (text[i] is not '\n' and not '\r')
                    text[i] = ' ';
            }

            at = end;
        }
    }

    private static void BlankRawText(string source, char[] scan, string element, List<(int, int)>? bodies)
    {
        var open = "<" + element;
        var close = "</" + element;
        var at = 0;
        while ((at = source.IndexOf(open, at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var after = at + open.Length;
            if (after < source.Length && IsNameChar(source[after]))
            {
                at = after;
                continue;
            }

            var bodyStart = source.IndexOf('>', after);
            if (bodyStart < 0)
                return;
            bodyStart++;

            var bodyEnd = source.IndexOf(close, bodyStart, StringComparison.OrdinalIgnoreCase);
            if (bodyEnd < 0)
                bodyEnd = source.Length;

            bodies?.Add((bodyStart, bodyEnd));
            for (var i = bodyStart; i < bodyEnd; i++)
            {
                if (scan[i] is not '\n' and not '\r')
                    scan[i] = ' ';
            }

            at = bodyEnd;
        }
    }

    private static List<ViewTag> ReadTags(string text)
    {
        var tags = new List<ViewTag>();
        var n = text.Length;
        var i = 0;
        while (i < n)
        {
            var lt = text.IndexOf('<', i);
            if (lt < 0)
                break;

            var p = lt + 1;
            var isEnd = p < n && text[p] == '/';
            if (isEnd)
                p++;

            if (p >= n || !IsLetter(text[p]))
            {
                i = lt + 1;
                continue;
            }

            var nameStart = p;
            while (p < n && IsNameChar(text[p]))
                p++;

            var tag = new ViewTag(text.Substring(nameStart, p - nameStart), lt, isEnd);
            p = ReadAttributes(text, p, tag);
            tag.End = p;
            tags.Add(tag);
            i = Math.Max(p, lt + 1);
        }

        return tags;
    }

    private static int ReadAttributes(string text, int p, ViewTag tag)
    {
        var n = text.Length;
        while (p < n)
        {
            var c = text[p];
            if (c == '>')
                return p + 1;
            if (c == '/' && p + 1 < n && text[p + 1] == '>')
            {
                tag.SelfClosing = true;
                return p + 2;
            }

            // A '<' here means this was never a tag (`i<count` in code): stop, and let the caller read on from it.
            if (c == '<')
                return p;
            if (c == '@')
            {
                p = SkipRazor(text, p);
                continue;
            }

            if (char.IsWhiteSpace(c) || !IsAttributeNameChar(c))
            {
                p++;
                continue;
            }

            var nameStart = p;
            while (p < n && IsAttributeNameChar(text[p]))
                p++;

            var attribute = new ViewAttribute(text.Substring(nameStart, p - nameStart), nameStart);
            tag.Attributes.Add(attribute);

            var q = SkipSpace(text, p);
            if (q >= n || text[q] != '=')
                continue;

            q = SkipSpace(text, q + 1);
            if (q < n && (text[q] == '"' || text[q] == '\''))
            {
                var end = ScanQuoted(text, q + 1, text[q]);
                attribute.SetValue(text.Substring(q + 1, end - q - 1), q + 1);
                p = Math.Min(n, end + 1);
            }
            else
            {
                var end = q;
                while (end < n && !char.IsWhiteSpace(text[end]) && text[end] != '>')
                    end = text[end] == '@' ? SkipRazor(text, end) : end + 1;
                attribute.SetValue(text.Substring(q, end - q), q);
                p = end;
            }
        }

        return p;
    }

    private static int ScanQuoted(string text, int p, char quote)
    {
        while (p < text.Length && text[p] != quote)
            p = text[p] == '@' ? SkipRazor(text, p) : p + 1;
        return p;
    }

    /// <summary>Skips the Razor expression starting at the '@' at <paramref name="at"/>.</summary>
    private static int SkipRazor(string text, int at)
    {
        var n = text.Length;
        var p = at + 1;
        if (p >= n)
            return p;
        if (text[p] == '@')
            return p + 1;
        if (text[p] is '(' or '{')
            return SkipBalanced(text, p) ?? p;
        if (!IsLetter(text[p]) && text[p] != '_')
            return p;

        while (true)
        {
            while (p < n && (char.IsLetterOrDigit(text[p]) || text[p] == '_'))
                p++;

            if (p < n && text[p] is '(' or '[')
            {
                if (SkipBalanced(text, p) is not { } after)
                    return p;
                p = after;
                continue;
            }

            var dot = p < n && text[p] == '?' ? p + 1 : p;
            if (dot + 1 < n && text[dot] == '.' && (IsLetter(text[dot + 1]) || text[dot + 1] == '_'))
            {
                p = dot + 1;
                continue;
            }

            return p;
        }
    }

    /// <summary>Skips a bracketed C# group, strings included; null when it never closes.</summary>
    private static int? SkipBalanced(string text, int open)
    {
        var n = text.Length;
        var depth = 0;
        var p = open;
        while (p < n)
        {
            var c = text[p];
            if (c is '(' or '[' or '{')
            {
                depth++;
                p++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
                p++;
                if (depth == 0)
                    return p;
            }
            else if (c is '"' or '\'')
            {
                var verbatim = p > 0 && (text[p - 1] == '@' || (text[p - 1] == '$' && p > 1 && text[p - 2] == '@'));
                var interpolated = p > 0 && (text[p - 1] == '$' || (text[p - 1] == '@' && p > 1 && text[p - 2] == '$'));
                p = SkipString(text, p, verbatim, interpolated && c == '"');
            }
            else
            {
                p++;
            }
        }

        return null;
    }

    private static int SkipString(string text, int open, bool verbatim, bool interpolated)
    {
        var quote = text[open];
        var p = open + 1;
        while (p < text.Length)
        {
            var c = text[p];
            if (!verbatim && c == '\\')
            {
                p += 2;
                continue;
            }

            if (interpolated && c == '{')
            {
                if (p + 1 < text.Length && text[p + 1] == '{')
                {
                    p += 2;
                    continue;
                }

                p = SkipBalanced(text, p) ?? p + 1;
                continue;
            }

            if (c == quote)
            {
                if (verbatim && p + 1 < text.Length && text[p + 1] == quote)
                {
                    p += 2;
                    continue;
                }

                return p + 1;
            }

            // An unclosed literal ends at its line: a stray apostrophe in prose must not swallow the file.
            if (c == '\n' && !verbatim)
                return p;
            p++;
        }

        return p;
    }

    private static int SkipSpace(string text, int p)
    {
        while (p < text.Length && char.IsWhiteSpace(text[p]))
            p++;
        return p;
    }

    private static bool IsLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c is '-' or ':' or '_' or '.';

    private static bool IsAttributeNameChar(char c) =>
        !char.IsWhiteSpace(c) && c is not ('"' or '\'' or '>' or '/' or '=' or '<' or '@' or '(' or ')' or '{' or '}' or ';' or ',');
}

/// <summary>A start or end tag in a view.</summary>
internal sealed class ViewTag(string name, int start, bool isEnd)
{
    public string Name { get; } = name;

    /// <summary>Offset of the '&lt;'.</summary>
    public int Start { get; } = start;

    /// <summary>Offset just past the '&gt;'.</summary>
    public int End { get; set; }

    public bool IsEnd { get; } = isEnd;

    public bool SelfClosing { get; set; }

    public List<ViewAttribute> Attributes { get; } = [];

    public ViewAttribute? Attribute(string name)
    {
        foreach (var attribute in Attributes)
        {
            if (string.Equals(attribute.Name, name, StringComparison.OrdinalIgnoreCase))
                return attribute;
        }

        return null;
    }

    public bool IsNamed(string name) => !IsEnd && string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>An attribute; <see cref="Value"/> is the raw text between the quotes, Razor and all.</summary>
internal sealed class ViewAttribute(string name, int nameStart)
{
    public string Name { get; } = name;

    public int NameStart { get; } = nameStart;

    public string? Value { get; private set; }

    public int ValueStart { get; private set; } = -1;

    public void SetValue(string value, int start)
    {
        Value = value;
        ValueStart = start;
    }
}
