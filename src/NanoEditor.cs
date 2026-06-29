using System.Drawing;
using System.Text;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using View = Terminal.Gui.ViewBase.View;
using TgDim = Terminal.Gui.ViewBase.Dim;
using DrawContext = Terminal.Gui.ViewBase.DrawContext;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace NanoSharp;

/// <summary>
/// A full-screen nano-style editor. It owns the whole terminal: a title bar, the edit
/// window, a status/prompt line and a two-row shortcut bar. Rendering only touches the
/// visible window (height rows x width cols) so it stays cheap on huge files.
/// </summary>
public sealed class NanoEditor : Runnable
{
    private enum Mode { Edit, Prompt, YesNo, ReplaceConfirm }

    private readonly TextBuffer _buf;
    private readonly Options _opt;
    private string? _fileName;

    // caret + viewport
    private int _line, _col;
    private int _goalCol;          // remembered display column for vertical motion
    private int _rowOff, _colOff;  // top-left of the visible window

    // cut buffer / mark
    private readonly StringBuilder _cut = new();
    private bool _lastWasCut;
    private Pos? _mark;

    // search / replace state
    private string _lastSearch = "";
    private string _replaceWith = "";
    private int _replaceCount;

    // status line
    private string _status = "";
    private bool _metaPending;

    // easter egg: the Konami code summons Clippy
    private static readonly KeyCode[] Konami =
    {
        KeyCode.CursorUp, KeyCode.CursorUp, KeyCode.CursorDown, KeyCode.CursorDown,
        KeyCode.CursorLeft, KeyCode.CursorRight, KeyCode.CursorLeft, KeyCode.CursorRight,
    };
    private int _konamiIdx;
    private bool _clippy;

    // prompt state
    private Mode _mode = Mode.Edit;
    private string _promptLabel = "";
    private readonly StringBuilder _promptText = new();
    private int _promptCursor;
    private Action<string?>? _onPromptCommit;
    private Action<bool?>? _onYesNo;
    private string _yesNoLabel = "";

    // colours
    private readonly Attribute _text = new(ColorName16.White, ColorName16.Black);
    private readonly Attribute _bar = new(ColorName16.Black, ColorName16.White);

    private int _width, _height;

    public NanoEditor(TextBuffer buf, string? fileName, Options opt)
    {
        _buf = buf;
        _opt = opt;
        _fileName = fileName;
        if (opt.NewlineOverride is { } nl) _buf.Newline = nl;

        Width = TgDim.Fill();
        Height = TgDim.Fill();
        CanFocus = true;
        SetScheme(new Scheme(_text));
    }

    public void SetStatus(string msg) => _status = msg;

    public void GotoPosition(int line1, int col1)
    {
        _line = Math.Clamp(line1 - 1, 0, _buf.LineCount - 1);
        _col = Math.Clamp(col1 - 1, 0, _buf.Line(_line).Length);
        _goalCol = DisplayCol(_line, _col);
    }

    // ============================================================== layout helpers

    private int Gutter => _opt.LineNumbers ? Math.Max(3, (_buf.LineCount).ToString().Length + 1) : 0;
    private int EditHeight => Math.Max(1, _height - 4);
    private int TextWidth => Math.Max(1, _width - Gutter);

    private int DisplayCol(int line, int idx)
    {
        string s = _buf.Line(line);
        int col = 0;
        int end = Math.Min(idx, s.Length);
        for (int i = 0; i < end; i++)
            col += s[i] == '\t' ? _opt.TabSize - (col % _opt.TabSize) : 1;
        return col;
    }

    private int ColFromDisplay(int line, int want)
    {
        string s = _buf.Line(line);
        int col = 0, i = 0;
        for (; i < s.Length; i++)
        {
            int w = s[i] == '\t' ? _opt.TabSize - (col % _opt.TabSize) : 1;
            if (col + w > want) break;
            col += w;
        }
        return i;
    }

    private string Expand(string s)
    {
        if (s.IndexOf('\t') < 0) return s;
        var sb = new StringBuilder(s.Length + 8);
        int col = 0;
        foreach (char c in s)
        {
            if (c == '\t') { int w = _opt.TabSize - (col % _opt.TabSize); sb.Append(' ', w); col += w; }
            else { sb.Append(c); col++; }
        }
        return sb.ToString();
    }

    private void EnsureVisible()
    {
        int eh = EditHeight, tw = TextWidth;
        if (_line < _rowOff) _rowOff = _line;
        else if (_line >= _rowOff + eh) _rowOff = _line - eh + 1;
        if (_rowOff < 0) _rowOff = 0;

        int d = DisplayCol(_line, _col);
        if (d < _colOff) _colOff = d;
        else if (d >= _colOff + tw) _colOff = d - tw + 1;
        if (_colOff < 0) _colOff = 0;
    }

    // ============================================================== drawing

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var vp = Viewport;
        _width = vp.Width;
        _height = vp.Height;
        if (_width <= 0 || _height < 4) return true;

        EnsureVisible();

        DrawTitle();
        DrawEdit();
        DrawStatus();
        DrawHelp();
        if (_clippy) { DrawClippy(); Cursor = new Cursor(); }
        else PlaceCursor();
        return true;
    }

    private void TrackKonami(KeyCode code)
    {
        if (code == Konami[_konamiIdx]) { if (++_konamiIdx == Konami.Length) { _konamiIdx = 0; _clippy = true; } }
        else _konamiIdx = code == Konami[0] ? 1 : 0;
    }

    private void DrawClippy()
    {
        string[] body =
        {
            "It looks like you're trying to edit a",
            "text file.",
            "",
            "Would you like help with that?",
            "",
            "          __",
            "         /  \\",
            "         |  |",
            "         @  @   -- nanosharp",
            "         |  |",
            "         \\__/",
        };
        int inner = 0;
        foreach (var s in body) inner = Math.Max(inner, s.Length);
        inner += 3;
        int w = inner + 2, h = body.Length + 2;
        if (w > _width || h > EditHeight)
        {
            _clippy = false;
            SetStatus("It looks like you're trying to edit a text file.");
            return;
        }
        int x0 = (_width - w) / 2;
        int y0 = 1 + Math.Max(0, (EditHeight - h) / 2);
        string bar = "+" + new string('-', inner) + "+";
        Put(x0, y0, bar, _bar);
        for (int i = 0; i < body.Length; i++)
            Put(x0, y0 + 1 + i, "| " + body[i].PadRight(inner - 1) + "|", _bar);
        Put(x0, y0 + h - 1, bar, _bar);
    }

    private void PutRaw(int x, int y, char ch)
    {
        if (x < 0 || y < 0 || x >= _width || y >= _height) return;
        AddRune(x, y, new Rune(ch));
    }

    private void Put(int x, int y, string s, Attribute a)
    {
        SetAttribute(a);
        for (int i = 0; i < s.Length; i++) PutRaw(x + i, y, s[i]);
    }

    private void FillRow(int y, Attribute a)
    {
        SetAttribute(a);
        for (int x = 0; x < _width; x++) PutRaw(x, y, ' ');
    }

    private void DrawTitle()
    {
        FillRow(0, _bar);
        string left = $"  nanosharp {Options.Version}";
        string name = _fileName ?? "New Buffer";
        if (_opt.ReadOnly) name += "  [Read Only]";
        string right = _buf.Modified ? "Modified  " : "";

        Put(0, 0, left, _bar);
        int center = Math.Max(left.Length + 1, (_width - name.Length) / 2);
        Put(center, 0, name, _bar);
        Put(_width - right.Length, 0, right, _bar);
    }

    private void DrawEdit()
    {
        int top = 1, eh = EditHeight, gut = Gutter, tw = TextWidth;
        var selRangeCache = _mark.HasValue;

        for (int row = 0; row < eh; row++)
        {
            int ln = _rowOff + row;
            int y = top + row;
            FillRow(y, _text);
            if (ln >= _buf.LineCount) continue;

            if (gut > 0)
            {
                string num = (ln + 1).ToString();
                Put(gut - 1 - num.Length, y, num, _bar);
            }

            string expanded = Expand(_buf.Line(ln));
            int len = expanded.Length;

            (int s, int e)? sel = selRangeCache ? SelectionDisplayRange(ln, len) : null;

            for (int i = 0; i < tw; i++)
            {
                int src = _colOff + i;
                char ch = src < len ? expanded[src] : ' ';
                if (i == 0 && _colOff > 0) ch = '$';
                else if (i == tw - 1 && len > _colOff + tw) ch = '$';

                Attribute a = (sel is { } r && src >= r.s && src < r.e) ? _bar : _text;
                SetAttribute(a);
                PutRaw(gut + i, y, ch);
            }
        }
    }

    private (int, int)? SelectionDisplayRange(int ln, int expandedLen)
    {
        if (_mark is not { } m) return null;
        Pos cur = new(_line, _col);
        (Pos a, Pos b) = m <= cur ? (m, cur) : (cur, m);
        if (ln < a.Line || ln > b.Line) return null;

        int startChar = ln == a.Line ? a.Col : 0;
        int endChar = ln == b.Line ? b.Col : _buf.Line(ln).Length;
        int s = DisplayCol(ln, startChar);
        int e = DisplayCol(ln, endChar);
        if (ln < b.Line) e = Math.Max(e, expandedLen); // span trailing portion of interior lines
        return (s, e);
    }

    private void DrawStatus()
    {
        int y = _height - 3;
        FillRow(y, _text);

        if (_mode == Mode.Prompt)
        {
            Put(0, y, _promptLabel, _bar);
            Put(_promptLabel.Length, y, _promptText.ToString(), _text);
            return;
        }
        if (_mode is Mode.YesNo or Mode.ReplaceConfirm)
        {
            Put(0, y, _yesNoLabel, _bar);
            return;
        }

        string msg = _status;
        if (msg.Length == 0 && _opt.ConstantShow) msg = LocationText();
        if (msg.Length == 0) return;

        if (_opt.ConstantShow && _status.Length == 0)
        {
            Put(0, y, msg, _text); // constant cursor read-out: left, plain
        }
        else
        {
            string framed = "[ " + msg + " ]";
            int x = Math.Max(0, (_width - framed.Length) / 2);
            Put(x, y, framed, _bar);
        }
    }

    private void DrawHelp()
    {
        int y1 = _height - 2, y2 = _height - 1;
        FillRow(y1, _text);
        FillRow(y2, _text);

        if (_mode == Mode.YesNo)
        {
            DrawHelpRow(y1, new[] { ("Y", "Yes") });
            DrawHelpRow(y2, new[] { ("N", "No"), ("^C", "Cancel") });
            return;
        }
        if (_mode == Mode.ReplaceConfirm)
        {
            DrawHelpRow(y1, new[] { ("Y", "Yes"), ("A", "All") });
            DrawHelpRow(y2, new[] { ("N", "No"), ("^C", "Cancel") });
            return;
        }
        if (_mode == Mode.Prompt)
        {
            DrawHelpRow(y1, new[] { ("^G", "Help"), ("Enter", "Confirm") });
            DrawHelpRow(y2, new[] { ("^C", "Cancel") });
            return;
        }

        DrawHelpRow(y1, new[] { ("^G", "Help"), ("^O", "Write Out"), ("^W", "Where Is"),
                                ("^K", "Cut"), ("^\\", "Replace"), ("^C", "Location") });
        DrawHelpRow(y2, new[] { ("^X", "Exit"), ("^R", "Read File"), ("^/", "Go To Line"),
                                ("^U", "Paste"), ("M-U", "Undo"), ("M-E", "Redo") });
    }

    private void DrawHelpRow(int y, (string key, string label)[] entries)
    {
        if (entries.Length == 0) return;
        int cell = _width / entries.Length;
        for (int i = 0; i < entries.Length; i++)
        {
            int x = i * cell;
            Put(x, y, entries[i].key, _bar);
            Put(x + entries[i].key.Length + 1, y, entries[i].label, _text);
        }
    }

    private void PlaceCursor()
    {
        int x, y;
        if (_mode == Mode.Prompt)
        {
            x = _promptLabel.Length + _promptCursor;
            y = _height - 3;
        }
        else
        {
            x = Gutter + DisplayCol(_line, _col) - _colOff;
            y = 1 + (_line - _rowOff);
            if (y < 1 || y > _height - 4) { Cursor = new Cursor(); return; }
        }
        // Style defaults to Hidden on a fresh Cursor, so an explicit visible style is required.
        // Default uses the terminal's own cursor (matching nano); --cursor overrides the shape.
        Cursor = new Cursor { Position = new Point(x, y), Style = _opt.Cursor };
    }

    private string LocationText()
    {
        long ch = 0;
        for (int i = 0; i < _line; i++) ch += _buf.Line(i).Length + 1;
        ch += _col;
        long total = _buf.CharCount;
        int linePct = _buf.LineCount > 1 ? (int)(100L * _line / (_buf.LineCount - 1)) : 100;
        int chPct = total > 0 ? (int)(100L * ch / total) : 0;
        return $"line {_line + 1}/{_buf.LineCount} ({linePct}%), col {_col + 1}, char {ch}/{total} ({chPct}%)";
    }

    // ============================================================== input

    protected override bool OnKeyDown(Key key)
    {
        if (_clippy) { _clippy = false; SetNeedsDraw(); return true; }

        switch (_mode)
        {
            case Mode.Prompt: HandlePrompt(key); break;
            case Mode.YesNo: HandleYesNo(key); break;
            case Mode.ReplaceConfirm: HandleReplaceConfirm(key); break;
            default: HandleEdit(key); break;
        }
        SetNeedsDraw();
        return true;
    }

    private void HandleEdit(Key key)
    {
        bool prevCut = _lastWasCut;
        _lastWasCut = false;
        _status = "";

        bool ctrl = key.KeyCode.HasFlag(KeyCode.CtrlMask);
        bool alt = key.KeyCode.HasFlag(KeyCode.AltMask);
        var code = key.KeyCode & ~(KeyCode.CtrlMask | KeyCode.AltMask | KeyCode.ShiftMask);
        int rune = key.AsRune.Value;

        if (_metaPending) { alt = true; _metaPending = false; }
        else if (!alt && !ctrl && code == KeyCode.Esc) { _metaPending = true; return; }

        // secret handshake
        if (ctrl || alt) _konamiIdx = 0;
        else { TrackKonami(code); if (_clippy) return; }

        // navigation / editing keys delivered as their own codes
        switch (code)
        {
            case KeyCode.CursorLeft: if (ctrl) WordLeft(); else MoveLeft(); return;
            case KeyCode.CursorRight: if (ctrl) WordRight(); else MoveRight(); return;
            case KeyCode.CursorUp: MoveVert(-1); return;
            case KeyCode.CursorDown: MoveVert(1); return;
            case KeyCode.Home: _col = 0; _goalCol = 0; return;
            case KeyCode.End: _col = _buf.Line(_line).Length; _goalCol = DisplayCol(_line, _col); return;
            case KeyCode.PageUp: Page(-1); return;
            case KeyCode.PageDown: Page(1); return;
            case KeyCode.Backspace: Backspace(); return;
            case KeyCode.Delete: DeleteChar(); return;
            case KeyCode.Enter: InsertNewline(); return;
            case KeyCode.Tab: InsertTab(); return;
        }

        if (alt)
        {
            switch (code)
            {
                case KeyCode.U: DoUndo(); return;
                case KeyCode.E: DoRedo(); return;
                case KeyCode.A: ToggleMark(); return;
                case KeyCode.W: SearchRepeat(); return;
                case KeyCode.C: _opt.ConstantShow = !_opt.ConstantShow; return;
                case KeyCode.N: _opt.LineNumbers = !_opt.LineNumbers; return;
                case KeyCode.I: _opt.AutoIndent = !_opt.AutoIndent; return;
                case KeyCode.D: _buf.Newline = NewlineMode.Dos; SetStatus("Converted to DOS format"); return;
                case KeyCode.M: _buf.Newline = NewlineMode.Mac; SetStatus("Converted to Mac format"); return;
                case KeyCode.G: PromptGoto(); return;
            }
            return;
        }

        if (ctrl)
        {
            switch (code)
            {
                case KeyCode.O: PromptWriteOut(); return;
                case KeyCode.X: DoExit(); return;
                case KeyCode.W: PromptSearch(); return;
                case KeyCode.K: Cut(prevCut); return;
                case KeyCode.U: Paste(); return;
                case KeyCode.G: ShowHelp(); return;
                case KeyCode.C: SetStatus(LocationText()); return;
                case KeyCode.A: _col = 0; _goalCol = 0; return;
                case KeyCode.E: _col = _buf.Line(_line).Length; _goalCol = DisplayCol(_line, _col); return;
                case KeyCode.Y: Page(-1); return;
                case KeyCode.V: Page(1); return;
                case KeyCode.D: DeleteChar(); return;
                case KeyCode.L: SetNeedsDraw(); return;
                case KeyCode.R: PromptReadFile(); return;
                case KeyCode.B: MoveLeft(); return;
                case KeyCode.F: MoveRight(); return;
                case KeyCode.P: MoveVert(-1); return;
                case KeyCode.N: MoveVert(1); return;
                case KeyCode.Space: ToggleMark(); return;
            }
            // control runes that don't arrive as letters
            switch (rune)
            {
                case 28: PromptReplace(); return;   // ^\
                case 31: PromptGoto(); return;      // ^_ / ^/
                case 30: ToggleMark(); return;      // ^^ (Ctrl+6)
            }
            return;
        }

        // printable text
        if (key.TryGetPrintableRune(out var pr) && pr.Value >= 32 && pr.Value != 127)
            InsertRune(pr);
    }

    // ---------------------------------------------------------------- movement

    private void MoveLeft()
    {
        if (_col > 0) _col--;
        else if (_line > 0) { _line--; _col = _buf.Line(_line).Length; }
        _goalCol = DisplayCol(_line, _col);
    }

    private void MoveRight()
    {
        if (_col < _buf.Line(_line).Length) _col++;
        else if (_line < _buf.LineCount - 1) { _line++; _col = 0; }
        _goalCol = DisplayCol(_line, _col);
    }

    private void MoveVert(int dir)
    {
        int nl = _line + dir;
        if (nl < 0 || nl >= _buf.LineCount) return;
        _line = nl;
        _col = ColFromDisplay(_line, _goalCol);
    }

    private void Page(int dir)
    {
        int step = Math.Max(1, EditHeight - 2);
        _line = Math.Clamp(_line + dir * step, 0, _buf.LineCount - 1);
        _rowOff = Math.Clamp(_rowOff + dir * step, 0, Math.Max(0, _buf.LineCount - 1));
        _col = ColFromDisplay(_line, _goalCol);
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    private void WordRight()
    {
        var s = _buf.Line(_line);
        if (_col >= s.Length) { MoveRight(); _goalCol = DisplayCol(_line, _col); return; }
        while (_col < s.Length && IsWord(s[_col])) _col++;
        while (_col < s.Length && !IsWord(s[_col])) _col++;
        _goalCol = DisplayCol(_line, _col);
    }

    private void WordLeft()
    {
        if (_col == 0) { MoveLeft(); _goalCol = DisplayCol(_line, _col); return; }
        var s = _buf.Line(_line);
        while (_col > 0 && !IsWord(s[_col - 1])) _col--;
        while (_col > 0 && IsWord(s[_col - 1])) _col--;
        _goalCol = DisplayCol(_line, _col);
    }

    // ---------------------------------------------------------------- editing

    private void InsertRune(Rune r)
    {
        if (Guard()) return;
        Pos end = _buf.Insert(_line, _col, r.ToString(), coalesce: true);
        _line = end.Line; _col = end.Col;
        _goalCol = DisplayCol(_line, _col);
    }

    private void InsertTab()
    {
        if (Guard()) return;
        string ins = "\t";
        if (_opt.TabsToSpaces)
        {
            int w = _opt.TabSize - (DisplayCol(_line, _col) % _opt.TabSize);
            ins = new string(' ', w);
        }
        Pos end = _buf.Insert(_line, _col, ins, coalesce: true);
        _line = end.Line; _col = end.Col;
        _goalCol = DisplayCol(_line, _col);
    }

    private void InsertNewline()
    {
        if (Guard()) return;
        string indent = "";
        if (_opt.AutoIndent)
        {
            string cur = _buf.Line(_line);
            int i = 0;
            while (i < _col && i < cur.Length && (cur[i] == ' ' || cur[i] == '\t')) i++;
            indent = cur[..i];
        }
        Pos end = _buf.Insert(_line, _col, "\n" + indent);
        _line = end.Line; _col = end.Col;
        _goalCol = DisplayCol(_line, _col);
    }

    private void Backspace()
    {
        if (Guard()) return;
        if (_col > 0) { _buf.Delete(new Pos(_line, _col - 1), new Pos(_line, _col), coalesceLeft: true); _col--; }
        else if (_line > 0)
        {
            int prev = _buf.Line(_line - 1).Length;
            _buf.Delete(new Pos(_line - 1, prev), new Pos(_line, 0));
            _line--; _col = prev;
        }
        _goalCol = DisplayCol(_line, _col);
    }

    private void DeleteChar()
    {
        if (Guard()) return;
        string s = _buf.Line(_line);
        if (_col < s.Length) _buf.Delete(new Pos(_line, _col), new Pos(_line, _col + 1));
        else if (_line < _buf.LineCount - 1) _buf.Delete(new Pos(_line, _col), new Pos(_line + 1, 0));
        _goalCol = DisplayCol(_line, _col);
    }

    private bool Guard()
    {
        if (_opt.ReadOnly) { SetStatus("File is being edited in view (read-only) mode"); return true; }
        return false;
    }

    // ---------------------------------------------------------------- mark / cut / paste

    private void ToggleMark()
    {
        if (_mark.HasValue) { _mark = null; SetStatus("Mark Unset"); }
        else { _mark = new Pos(_line, _col); SetStatus("Mark Set"); }
    }

    private void Cut(bool continueCut)
    {
        if (Guard()) return;
        if (_mark.HasValue) { CutRegion(); return; }

        if (!continueCut) _cut.Clear();
        string lineText = _buf.Line(_line);
        if (_line < _buf.LineCount - 1)
            _buf.Delete(new Pos(_line, 0), new Pos(_line + 1, 0));
        else if (lineText.Length > 0)
            _buf.Delete(new Pos(_line, 0), new Pos(_line, lineText.Length));
        _cut.Append(lineText).Append('\n');
        _col = 0; _goalCol = 0;
        _lastWasCut = true;
    }

    private void CutRegion()
    {
        Pos cur = new(_line, _col);
        (Pos a, Pos b) = _mark!.Value <= cur ? (_mark.Value, cur) : (cur, _mark.Value);
        _cut.Clear();
        // reconstruct removed text for the cut buffer
        if (a.Line == b.Line) _cut.Append(_buf.Line(a.Line)[a.Col..b.Col]);
        else
        {
            _cut.Append(_buf.Line(a.Line)[a.Col..]).Append('\n');
            for (int k = a.Line + 1; k < b.Line; k++) _cut.Append(_buf.Line(k)).Append('\n');
            _cut.Append(_buf.Line(b.Line)[..b.Col]);
        }
        _buf.Delete(a, b);
        _line = a.Line; _col = a.Col;
        _goalCol = DisplayCol(_line, _col);
        _mark = null;
    }

    private void Paste()
    {
        if (Guard()) return;
        if (_cut.Length == 0) { SetStatus("Cutbuffer is empty"); return; }
        Pos end = _buf.Insert(_line, _col, _cut.ToString());
        _line = end.Line; _col = end.Col;
        _goalCol = DisplayCol(_line, _col);
    }

    private void DoUndo()
    {
        if (_buf.Undo() is { } p) { _line = p.Line; _col = p.Col; _goalCol = DisplayCol(_line, _col); SetStatus("Undid action"); }
        else SetStatus("Nothing to undo");
    }

    private void DoRedo()
    {
        if (_buf.Redo() is { } p) { _line = p.Line; _col = p.Col; _goalCol = DisplayCol(_line, _col); SetStatus("Redid action"); }
        else SetStatus("Nothing to redo");
    }

    // ============================================================== prompts

    private void BeginPrompt(string label, string initial, Action<string?> commit)
    {
        _mode = Mode.Prompt;
        _promptLabel = label;
        _promptText.Clear();
        _promptText.Append(initial);
        _promptCursor = initial.Length;
        _onPromptCommit = commit;
    }

    private void HandlePrompt(Key key)
    {
        bool ctrl = key.KeyCode.HasFlag(KeyCode.CtrlMask);
        var code = key.KeyCode & ~(KeyCode.CtrlMask | KeyCode.AltMask | KeyCode.ShiftMask);

        if (code == KeyCode.Esc || (ctrl && code == KeyCode.C))
        {
            _mode = Mode.Edit; _onPromptCommit?.Invoke(null); _onPromptCommit = null;
            SetStatus("Cancelled"); return;
        }
        if (code == KeyCode.Enter)
        {
            string val = _promptText.ToString();
            _mode = Mode.Edit;
            var cb = _onPromptCommit; _onPromptCommit = null;
            cb?.Invoke(val);
            return;
        }
        switch (code)
        {
            case KeyCode.Backspace: if (_promptCursor > 0) { _promptText.Remove(--_promptCursor, 1); } return;
            case KeyCode.Delete: if (_promptCursor < _promptText.Length) _promptText.Remove(_promptCursor, 1); return;
            case KeyCode.CursorLeft: if (_promptCursor > 0) _promptCursor--; return;
            case KeyCode.CursorRight: if (_promptCursor < _promptText.Length) _promptCursor++; return;
            case KeyCode.Home: _promptCursor = 0; return;
            case KeyCode.End: _promptCursor = _promptText.Length; return;
        }
        if (!ctrl && key.TryGetPrintableRune(out var pr) && pr.Value >= 32 && pr.Value != 127)
        {
            _promptText.Insert(_promptCursor, pr.ToString());
            _promptCursor += pr.ToString().Length;
        }
    }

    private void BeginYesNo(string label, Action<bool?> answer)
    {
        _mode = Mode.YesNo;
        _yesNoLabel = label;
        _onYesNo = answer;
    }

    private void HandleYesNo(Key key)
    {
        bool ctrl = key.KeyCode.HasFlag(KeyCode.CtrlMask);
        var code = key.KeyCode & ~(KeyCode.CtrlMask | KeyCode.AltMask | KeyCode.ShiftMask);
        var cb = _onYesNo;

        if (code == KeyCode.Esc || (ctrl && code == KeyCode.C)) { _mode = Mode.Edit; _onYesNo = null; cb?.Invoke(null); SetStatus("Cancelled"); return; }
        int r = key.AsRune.Value;
        if (r is 'y' or 'Y') { _mode = Mode.Edit; _onYesNo = null; cb?.Invoke(true); }
        else if (r is 'n' or 'N') { _mode = Mode.Edit; _onYesNo = null; cb?.Invoke(false); }
    }

    // ---------------------------------------------------------------- write out

    private void PromptWriteOut()
    {
        BeginPrompt("File Name to Write: ", _fileName ?? "", name =>
        {
            if (string.IsNullOrWhiteSpace(name)) { SetStatus("Cancelled"); return; }
            WriteOut(name);
        });
    }

    private void WriteOut(string name)
    {
        try
        {
            int n = _buf.Save(name);
            _fileName = name;
            SetStatus($"Wrote {n} line{(n == 1 ? "" : "s")}");
        }
        catch (Exception e) { SetStatus("Error writing " + name + ": " + e.Message); }
    }

    // ---------------------------------------------------------------- exit

    private void DoExit()
    {
        if (!_buf.Modified) { RequestStop(); return; }
        BeginYesNo("Save modified buffer? ", answer =>
        {
            if (answer is null) return;            // cancel
            if (answer == false) { RequestStop(); return; }
            if (_fileName is { } f)
            {
                WriteOut(f);
                if (!_buf.Modified) RequestStop();
            }
            else
            {
                BeginPrompt("File Name to Write: ", "", name =>
                {
                    if (string.IsNullOrWhiteSpace(name)) { SetStatus("Cancelled"); return; }
                    WriteOut(name);
                    if (!_buf.Modified) RequestStop();
                });
            }
        });
    }

    // ---------------------------------------------------------------- read file

    private void PromptReadFile()
    {
        BeginPrompt("File to insert: ", "", path =>
        {
            if (string.IsNullOrWhiteSpace(path)) { SetStatus("Cancelled"); return; }
            try
            {
                string text = File.ReadAllText(path).Replace("\r\n", "\n").Replace('\r', '\n');
                Pos end = _buf.Insert(_line, _col, text);
                _line = end.Line; _col = end.Col; _goalCol = DisplayCol(_line, _col);
                SetStatus($"Inserted {path}");
            }
            catch (Exception e) { SetStatus("Error reading " + path + ": " + e.Message); }
        });
    }

    // ---------------------------------------------------------------- search

    private void PromptSearch()
    {
        string hint = _lastSearch.Length > 0 ? $" [{_lastSearch}]" : "";
        BeginPrompt($"Search{hint}: ", "", term =>
        {
            if (term is null) return;
            if (term.Length == 0) term = _lastSearch;
            if (term.Length == 0) { SetStatus("Cancelled"); return; }
            _lastSearch = term;
            DoSearch(forward: true, fromNext: false);
        });
    }

    private void SearchRepeat()
    {
        if (_lastSearch.Length == 0) { PromptSearch(); return; }
        DoSearch(forward: true, fromNext: true);
    }

    private void DoSearch(bool forward, bool fromNext)
    {
        int startCol = fromNext ? _col + 1 : _col;
        int startLine = _line;
        if (startCol > _buf.Line(_line).Length) { startLine = Math.Min(_line + 1, _buf.LineCount - 1); startCol = 0; }

        Pos? hit = _buf.Find(_lastSearch, startLine, startCol, forward, _opt.CaseSensitive);
        if (hit is { } p)
        {
            bool wrapped = forward ? (p.Line < _line || (p.Line == _line && p.Col < _col)) : false;
            _line = p.Line; _col = p.Col; _goalCol = DisplayCol(_line, _col);
            SetStatus(wrapped ? "Search Wrapped" : $"Found \"{_lastSearch}\"");
        }
        else SetStatus($"\"{_lastSearch}\" not found");
    }

    // ---------------------------------------------------------------- replace

    private void PromptReplace()
    {
        string hint = _lastSearch.Length > 0 ? $" [{_lastSearch}]" : "";
        BeginPrompt($"Search (to replace){hint}: ", "", term =>
        {
            if (term is null) return;
            if (term.Length == 0) term = _lastSearch;
            if (term.Length == 0) { SetStatus("Cancelled"); return; }
            _lastSearch = term;
            BeginPrompt("Replace with: ", _replaceWith, rep =>
            {
                if (rep is null) return;
                _replaceWith = rep;
                _replaceCount = 0;
                StartReplace();
            });
        });
    }

    private Pos? FindForwardNoWrap(Pos from)
    {
        var cmp = _opt.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (int li = from.Line; li < _buf.LineCount; li++)
        {
            int start = li == from.Line ? from.Col : 0;
            if (start > _buf.Line(li).Length) continue;
            int idx = _buf.Line(li).IndexOf(_lastSearch, start, cmp);
            if (idx >= 0) return new Pos(li, idx);
        }
        return null;
    }

    private void StartReplace()
    {
        Pos? hit = FindForwardNoWrap(new Pos(_line, _col));
        if (hit is null) { SetStatus(_replaceCount > 0 ? $"Replaced {_replaceCount} instances" : $"\"{_lastSearch}\" not found"); return; }
        _line = hit.Value.Line; _col = hit.Value.Col; _goalCol = DisplayCol(_line, _col);
        _mode = Mode.ReplaceConfirm;
        _yesNoLabel = "Replace this instance? ";
    }

    private void HandleReplaceConfirm(Key key)
    {
        bool ctrl = key.KeyCode.HasFlag(KeyCode.CtrlMask);
        var code = key.KeyCode & ~(KeyCode.CtrlMask | KeyCode.AltMask | KeyCode.ShiftMask);
        int r = key.AsRune.Value;

        if (code == KeyCode.Esc || (ctrl && code == KeyCode.C))
        { _mode = Mode.Edit; SetStatus($"Replaced {_replaceCount} instances"); return; }

        if (r is 'a' or 'A') { _mode = Mode.Edit; ReplaceAllFromHere(); return; }
        if (r is 'y' or 'Y' or ' ') { ReplaceCurrent(); _mode = Mode.Edit; StartReplace(); return; }
        if (r is 'n' or 'N')
        {
            _mode = Mode.Edit;
            _col += 1; // skip this match
            StartReplace();
        }
    }

    private void ReplaceCurrent()
    {
        var to = new Pos(_line, _col + _lastSearch.Length);
        _buf.Delete(new Pos(_line, _col), to);
        Pos end = _buf.Insert(_line, _col, _replaceWith);
        _line = end.Line; _col = end.Col; _goalCol = DisplayCol(_line, _col);
        _replaceCount++;
    }

    private void ReplaceAllFromHere()
    {
        while (FindForwardNoWrap(new Pos(_line, _col)) is { } hit)
        {
            _line = hit.Line; _col = hit.Col;
            ReplaceCurrent();
        }
        SetStatus($"Replaced {_replaceCount} instances");
    }

    // ---------------------------------------------------------------- goto

    private void PromptGoto()
    {
        BeginPrompt("Enter line number, column number: ", "", s =>
        {
            if (string.IsNullOrWhiteSpace(s)) { SetStatus("Cancelled"); return; }
            var parts = s.Split(',', 2);
            if (int.TryParse(parts[0].Trim(), out int ln))
            {
                int cl = 1;
                if (parts.Length > 1) int.TryParse(parts[1].Trim(), out cl);
                GotoPosition(ln, cl);
            }
            else SetStatus("Invalid line number");
        });
    }

    // ---------------------------------------------------------------- help

    private void ShowHelp() => SetStatus("nanosharp: ^O save  ^X exit  ^W find  ^\\ replace  ^K cut  ^U paste  ^/ goto  M-U/M-E undo/redo");

    // ============================================================== test hooks (headless)
    internal void TestResize(int w, int h) { _width = w; _height = h; }
    internal void TestFeed(Key k) => OnKeyDown(k);
    internal (int line, int col) TestCaret => (_line, _col);
    internal int TestLineCount => _buf.LineCount;
    internal bool TestClippy => _clippy;
    internal string TestDump()
    {
        var parts = new string[_buf.LineCount];
        for (int i = 0; i < _buf.LineCount; i++) parts[i] = _buf.Line(i);
        return string.Join("\n", parts);
    }
}
