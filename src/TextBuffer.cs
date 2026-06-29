using System.Text;

namespace NanoSharp;

/// <summary>A position in the buffer: zero-based line and char-column.</summary>
public readonly record struct Pos(int Line, int Col)
{
    public static bool operator <(Pos a, Pos b) => a.Line != b.Line ? a.Line < b.Line : a.Col < b.Col;
    public static bool operator >(Pos a, Pos b) => b < a;
    public static bool operator <=(Pos a, Pos b) => !(a > b);
    public static bool operator >=(Pos a, Pos b) => !(a < b);
}

public enum NewlineMode { Auto, Unix, Dos, Mac }

/// <summary>
/// The document model. Lines are stored without their terminators in a flat list,
/// which gives O(1) random access for rendering only the visible window and keeps
/// per-keystroke edits O(line-length). Newlines inside inserted/deleted text use '\n'.
/// Undo/redo is operation-based (no whole-file snapshots) with simple typing coalescing.
/// </summary>
public sealed class TextBuffer
{
    private readonly List<string> _lines;

    public TextBuffer() => _lines = new List<string> { string.Empty };

    public int LineCount => _lines.Count;
    public string Line(int i) => _lines[i];
    public bool Modified { get; set; }
    public bool ExistedOnDisk { get; private set; }

    /// <summary>How this buffer was/will be terminated when written.</summary>
    public NewlineMode Newline { get; set; } = NewlineMode.Unix;
    /// <summary>Whether the original file ended with a trailing newline (nano preserves this).</summary>
    public bool FinalNewline { get; set; } = true;

    private readonly List<Edit> _undo = new();
    private readonly List<Edit> _redo = new();

    private struct Edit { public bool Insert; public int Line, Col; public string Text; }

    public long CharCount
    {
        get
        {
            long n = 0;
            for (int i = 0; i < _lines.Count; i++) n += _lines[i].Length + 1; // + newline
            return n > 0 ? n - 1 : 0;
        }
    }

    // ---------------------------------------------------------------- load / save

    public static TextBuffer Load(string path, out string? error)
    {
        error = null;
        var buf = new TextBuffer();
        try
        {
            if (!File.Exists(path))
            {
                buf.ExistedOnDisk = false;
                buf.Newline = NewlineMode.Unix; // nano defaults new files to Unix (LF); override with --dos/--mac
                return buf;
            }
            string text = File.ReadAllText(path); // UTF-8 (BOM-aware) by default
            buf.ExistedOnDisk = true;
            buf.LoadText(text);
        }
        catch (Exception e)
        {
            error = e.Message;
        }
        return buf;
    }

    private void LoadText(string text)
    {
        if (text.Contains("\r\n")) Newline = NewlineMode.Dos;
        else if (text.Contains('\r')) Newline = NewlineMode.Mac;
        else Newline = NewlineMode.Unix;

        string norm = text.Replace("\r\n", "\n").Replace('\r', '\n');
        FinalNewline = norm.Length > 0 && norm[^1] == '\n';
        if (FinalNewline) norm = norm[..^1];

        _lines.Clear();
        int start = 0;
        for (int i = 0; i < norm.Length; i++)
        {
            if (norm[i] == '\n') { _lines.Add(norm[start..i]); start = i + 1; }
        }
        _lines.Add(norm[start..]);
        if (_lines.Count == 0) _lines.Add(string.Empty);
    }

    public string NewlineString => Newline switch
    {
        NewlineMode.Dos => "\r\n",
        NewlineMode.Mac => "\r",
        _ => "\n",
    };

    /// <summary>Writes the buffer to <paramref name="path"/> and returns the number of lines written.</summary>
    public int Save(string path)
    {
        string nl = NewlineString;
        bool empty = _lines.Count == 1 && _lines[0].Length == 0;
        var sb = new StringBuilder(empty ? 0 : (int)CharCount + _lines.Count * nl.Length);
        if (!empty)
        {
            for (int i = 0; i < _lines.Count; i++)
            {
                sb.Append(_lines[i]);
                if (i < _lines.Count - 1) sb.Append(nl);
            }
            if (FinalNewline) sb.Append(nl);
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Modified = false;
        return empty ? 0 : _lines.Count;
    }

    // ---------------------------------------------------------------- raw mutators

    private Pos RawInsert(int line, int col, string text)
    {
        int nl = text.IndexOf('\n');
        if (nl < 0)
        {
            _lines[line] = _lines[line].Insert(col, text);
            return new Pos(line, col + text.Length);
        }
        string orig = _lines[line];
        string head = orig[..col];
        string tail = orig[col..];

        int segStart = 0, cur = line, lastLen = 0;
        bool first = true;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || text[i] == '\n')
            {
                string seg = text[segStart..i];
                if (first) { _lines[line] = head + seg; first = false; }
                else { cur++; _lines.Insert(cur, seg); }
                lastLen = seg.Length;
                segStart = i + 1;
            }
        }
        // append the original tail to the final inserted segment
        _lines[cur] += tail;
        return new Pos(cur, lastLen);
    }

    private string RawDelete(Pos from, Pos to)
    {
        if (from.Line == to.Line)
        {
            string s = _lines[from.Line];
            string removed = s.Substring(from.Col, to.Col - from.Col);
            _lines[from.Line] = s.Remove(from.Col, to.Col - from.Col);
            return removed;
        }
        var sb = new StringBuilder();
        sb.Append(_lines[from.Line].AsSpan(from.Col));
        sb.Append('\n');
        for (int k = from.Line + 1; k < to.Line; k++) { sb.Append(_lines[k]); sb.Append('\n'); }
        sb.Append(_lines[to.Line].AsSpan(0, to.Col));

        string merged = _lines[from.Line][..from.Col] + _lines[to.Line][to.Col..];
        _lines.RemoveRange(from.Line, to.Line - from.Line + 1);
        _lines.Insert(from.Line, merged);
        return sb.ToString();
    }

    private static Pos Advance(Pos p, string text)
    {
        int count = 0, last = -1;
        for (int i = 0; i < text.Length; i++) if (text[i] == '\n') { count++; last = i; }
        return count == 0 ? new Pos(p.Line, p.Col + text.Length)
                          : new Pos(p.Line + count, text.Length - last - 1);
    }

    // ---------------------------------------------------------------- public edits

    public Pos Insert(int line, int col, string text, bool coalesce = false)
    {
        if (text.Length == 0) return new Pos(line, col);
        _redo.Clear();
        Pos end = RawInsert(line, col, text);
        Modified = true;

        if (coalesce && text.IndexOf('\n') < 0 && _undo.Count > 0)
        {
            Edit e = _undo[^1];
            if (e.Insert && e.Text.IndexOf('\n') < 0 && e.Line == line && e.Col + e.Text.Length == col)
            {
                e.Text += text;
                _undo[^1] = e;
                return end;
            }
        }
        _undo.Add(new Edit { Insert = true, Line = line, Col = col, Text = text });
        return end;
    }

    public Pos Delete(Pos from, Pos to, bool coalesceLeft = false)
    {
        if (from == to) return from;
        string removed = RawDelete(from, to);
        Modified = true;
        _redo.Clear();

        if (coalesceLeft && removed.IndexOf('\n') < 0 && _undo.Count > 0)
        {
            Edit e = _undo[^1];
            if (!e.Insert && e.Text.IndexOf('\n') < 0 && e.Line == from.Line && to.Col == e.Col)
            {
                e.Text = removed + e.Text;
                e.Col = from.Col;
                _undo[^1] = e;
                return from;
            }
        }
        _undo.Add(new Edit { Insert = false, Line = from.Line, Col = from.Col, Text = removed });
        return from;
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public Pos? Undo()
    {
        if (_undo.Count == 0) return null;
        Edit e = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Pos cur;
        if (e.Insert)
        {
            Pos start = new(e.Line, e.Col);
            RawDelete(start, Advance(start, e.Text));
            cur = start;
        }
        else
        {
            RawInsert(e.Line, e.Col, e.Text);
            cur = Advance(new Pos(e.Line, e.Col), e.Text);
        }
        _redo.Add(e);
        Modified = true;
        return cur;
    }

    public Pos? Redo()
    {
        if (_redo.Count == 0) return null;
        Edit e = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        Pos cur;
        if (e.Insert) cur = RawInsert(e.Line, e.Col, e.Text);
        else { Pos start = new(e.Line, e.Col); RawDelete(start, Advance(start, e.Text)); cur = start; }
        _undo.Add(e);
        Modified = true;
        return cur;
    }

    // ---------------------------------------------------------------- search

    /// <summary>Finds <paramref name="needle"/> starting at (line,col), wrapping once. Returns match start or null.</summary>
    public Pos? Find(string needle, int line, int col, bool forward, bool caseSensitive)
    {
        if (needle.Length == 0) return null;
        var cmp = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        int n = _lines.Count;

        if (forward)
        {
            for (int step = 0; step <= n; step++)
            {
                int li = (line + step) % n;
                int from = step == 0 ? col : 0;
                int idx = _lines[li].IndexOf(needle, Math.Min(from, _lines[li].Length), cmp);
                if (idx >= 0) return new Pos(li, idx);
            }
        }
        else
        {
            for (int step = 0; step <= n; step++)
            {
                int li = ((line - step) % n + n) % n;
                int upto = step == 0 ? col - 1 : _lines[li].Length;
                if (upto < 0) continue;
                int searchLen = Math.Min(upto + needle.Length, _lines[li].Length);
                int idx = _lines[li].LastIndexOf(needle, Math.Max(0, Math.Min(searchLen - 1, _lines[li].Length - 1)), cmp);
                if (idx >= 0 && (step != 0 || idx < col)) return new Pos(li, idx);
            }
        }
        return null;
    }
}
