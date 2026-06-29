using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace NanoSharp;

/// <summary>Headless tests for the buffer (no terminal needed). Run with `nanosharp --selftest`.</summary>
internal static class SelfTest
{
    private static int _fail;

    public static int Run()
    {
        InsertAndLines();
        MultiLineInsert();
        DeleteAcrossLines();
        UndoRedo();
        Coalescing();
        SearchWrap();
        SaveRoundTrip();
        EditorRouting();

        Console.WriteLine(_fail == 0 ? "ALL TESTS PASSED" : $"{_fail} TEST(S) FAILED");
        return _fail == 0 ? 0 : 1;
    }

    private static void Check(bool cond, string name)
    {
        Console.WriteLine((cond ? "ok   " : "FAIL ") + name);
        if (!cond) _fail++;
    }

    private static string Dump(TextBuffer b)
    {
        var parts = new string[b.LineCount];
        for (int i = 0; i < b.LineCount; i++) parts[i] = b.Line(i);
        return string.Join("|", parts);
    }

    private static void InsertAndLines()
    {
        var b = new TextBuffer();
        b.Insert(0, 0, "hello");
        Check(Dump(b) == "hello", "insert simple");
        var end = b.Insert(0, 5, " world");
        Check(end == new Pos(0, 11) && Dump(b) == "hello world", "insert append + end pos");
    }

    private static void MultiLineInsert()
    {
        var b = new TextBuffer();
        b.Insert(0, 0, "abcdef");
        var end = b.Insert(0, 3, "X\nY\nZ");
        Check(Dump(b) == "abcX|Y|Zdef", "multi-line insert splits line");
        Check(end == new Pos(2, 1), "multi-line insert end pos");
    }

    private static void DeleteAcrossLines()
    {
        var b = new TextBuffer();
        b.Insert(0, 0, "abc\ndef\nghi");
        b.Delete(new Pos(0, 1), new Pos(2, 1));
        Check(Dump(b) == "ahi", "delete across lines merges");
    }

    private static void UndoRedo()
    {
        var b = new TextBuffer();
        b.Insert(0, 0, "foo\nbar");
        b.Delete(new Pos(0, 0), new Pos(0, 3)); // remove "foo"
        Check(Dump(b) == "|bar", "delete then state");
        var u1 = b.Undo();
        Check(Dump(b) == "foo|bar" && u1 == new Pos(0, 3), "undo delete restores");
        var u2 = b.Undo();
        Check(Dump(b) == "" && u2 == new Pos(0, 0), "undo insert removes all");
        b.Redo();
        Check(Dump(b) == "foo|bar", "redo insert");
        b.Redo();
        Check(Dump(b) == "|bar", "redo delete");
    }

    private static void Coalescing()
    {
        var b = new TextBuffer();
        var p = new Pos(0, 0);
        foreach (char c in "hello")
            p = b.Insert(p.Line, p.Col, c.ToString(), coalesce: true);
        Check(Dump(b) == "hello", "coalesced typing builds text");
        b.Undo();
        Check(Dump(b) == "", "coalesced typing undoes as one unit");
    }

    private static void SearchWrap()
    {
        var b = new TextBuffer();
        b.Insert(0, 0, "alpha\nbeta\nalpha");
        var hit = b.Find("alpha", 1, 0, forward: true, caseSensitive: false);
        Check(hit == new Pos(2, 0), "search forward finds next");
        var wrap = b.Find("alpha", 2, 1, forward: true, caseSensitive: false);
        Check(wrap == new Pos(0, 0), "search wraps to top");
        var ci = b.Find("ALPHA", 0, 0, forward: true, caseSensitive: false);
        Check(ci == new Pos(0, 0), "search case-insensitive");
    }

    private static void Type(NanoEditor ed, string s)
    {
        foreach (char c in s) ed.TestFeed(new Key(c));
    }

    private static void EditorRouting()
    {
        // --- typing, home/end, enter, backspace, line-join ---
        var ed = new NanoEditor(new TextBuffer(), null, new Options());
        ed.TestResize(80, 24);
        Type(ed, "abc");
        Check(ed.TestDump() == "abc" && ed.TestCaret == (0, 3), "key: type inserts");
        ed.TestFeed(new Key(KeyCode.A).WithCtrl);              // ^A home
        Type(ed, "X");
        Check(ed.TestDump() == "Xabc" && ed.TestCaret == (0, 1), "key: ^A home + insert");
        ed.TestFeed(new Key(KeyCode.E).WithCtrl);              // ^E end
        ed.TestFeed(new Key(KeyCode.Enter));
        Type(ed, "def");
        Check(ed.TestDump() == "Xabc\ndef" && ed.TestCaret == (1, 3), "key: enter splits + type");
        ed.TestFeed(new Key(KeyCode.Backspace));
        ed.TestFeed(new Key(KeyCode.Backspace));
        ed.TestFeed(new Key(KeyCode.Backspace));
        Check(ed.TestDump() == "Xabc\n" && ed.TestCaret == (1, 0), "key: backspace clears line");
        ed.TestFeed(new Key(KeyCode.Backspace));
        Check(ed.TestDump() == "Xabc" && ed.TestCaret == (0, 4) && ed.TestLineCount == 1, "key: backspace joins lines");

        // --- cut / paste ---
        ed.TestFeed(new Key(KeyCode.A).WithCtrl);              // home
        ed.TestFeed(new Key(KeyCode.K).WithCtrl);              // ^K cut line
        Check(ed.TestDump() == "" && ed.TestLineCount == 1, "key: ^K cut line");
        ed.TestFeed(new Key(KeyCode.U).WithCtrl);              // ^U paste
        Check(ed.TestDump() == "Xabc\n" && ed.TestCaret == (1, 0), "key: ^U paste");

        // --- undo (M-U) of the paste ---
        ed.TestFeed(new Key(KeyCode.U).WithAlt);
        Check(ed.TestDump() == "" && ed.TestLineCount == 1, "key: M-U undo");

        // --- search via the prompt line ---
        var b2 = new TextBuffer();
        b2.Insert(0, 0, "foo bar foo");
        var ed2 = new NanoEditor(b2, null, new Options());
        ed2.TestResize(80, 24);
        ed2.TestFeed(new Key(KeyCode.W).WithCtrl);             // ^W where is
        Type(ed2, "bar");
        ed2.TestFeed(new Key(KeyCode.Enter));
        Check(ed2.TestCaret == (0, 4), "key: ^W search moves caret to match");

        // --- easter egg: the Konami code summons Clippy ---
        var ed3 = new NanoEditor(new TextBuffer(), null, new Options());
        ed3.TestResize(80, 24);
        foreach (var k in new[] { KeyCode.CursorUp, KeyCode.CursorUp, KeyCode.CursorDown, KeyCode.CursorDown,
                                  KeyCode.CursorLeft, KeyCode.CursorRight, KeyCode.CursorLeft, KeyCode.CursorRight })
            ed3.TestFeed(new Key(k));
        Check(ed3.TestClippy, "egg: Konami code summons Clippy");
        ed3.TestFeed(new Key('z'));
        Check(!ed3.TestClippy, "egg: any key dismisses Clippy");
    }

    private static void SaveRoundTrip()
    {
        string path = Path.Combine(Path.GetTempPath(), "nanosharp_selftest_" + Environment.ProcessId + ".txt");
        try
        {
            var b = new TextBuffer();
            b.Insert(0, 0, "line1\nline2\nline3");
            b.Newline = NewlineMode.Unix;
            int n = b.Save(path);
            Check(n == 3, "save reports line count");
            string raw = File.ReadAllText(path);
            Check(raw == "line1\nline2\nline3\n", "save writes LF + trailing newline");

            var reloaded = TextBuffer.Load(path, out var e);
            Check(e is null && Dump(reloaded) == "line1|line2|line3", "reload round-trips");
        }
        finally { try { File.Delete(path); } catch { } }
    }
}
