using NanoSharp;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;

return NanoSharp.Cli.Run(args);

namespace NanoSharp
{
    internal static class Cli
    {
        public static int Run(string[] args)
        {
            var opt = new Options();
            string? file = null;
            string? driver = null;
            int gotoLine = 0, gotoCol = 1;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                switch (a)
                {
                    case "-h" or "--help": PrintHelp(); return 0;
                    case "-V" or "--version": Console.WriteLine($"nanosharp {Options.Version}"); return 0;
                    case "--selftest": return SelfTest.Run();
                    case "--smoke": return Smoke();
                    case "-E" or "--tabstospaces": opt.TabsToSpaces = true; break;
                    case "-i" or "--autoindent": opt.AutoIndent = true; break;
                    case "-c" or "--constantshow": opt.ConstantShow = true; break;
                    case "-l" or "--linenumbers": opt.LineNumbers = true; break;
                    case "-v" or "--view": opt.ReadOnly = true; break;
                    case "-s" or "--casesensitive": opt.CaseSensitive = true; break;
                    case "--unix": opt.NewlineOverride = NewlineMode.Unix; break;
                    case "--dos": opt.NewlineOverride = NewlineMode.Dos; break;
                    case "--mac": opt.NewlineOverride = NewlineMode.Mac; break;
                    case "-T": if (i + 1 < args.Length && int.TryParse(args[++i], out int t)) opt.TabSize = Math.Max(1, t); break;
                    case "--driver": if (i + 1 < args.Length) driver = args[++i]; break;
                    case "--cursor": if (i + 1 < args.Length && ParseCursor(args[++i]) is { } cs) opt.Cursor = cs; break;
                    default:
                        if (a.StartsWith("--tabsize=") && int.TryParse(a[10..], out int ts)) opt.TabSize = Math.Max(1, ts);
                        else if (a.StartsWith("--cursor=") && ParseCursor(a[9..]) is { } cs2) opt.Cursor = cs2;
                        else if (a.StartsWith('+')) ParseGoto(a, ref gotoLine, ref gotoCol);
                        else if (a.StartsWith("--")) { Console.Error.WriteLine($"nanosharp: unknown option '{a}'"); return 2; }
                        else if (a.StartsWith('-') && a.Length > 1) { foreach (char c in a[1..]) ApplyShort(c, opt); }
                        else file ??= a;
                        break;
                }
            }

            string? err = null;
            TextBuffer buf = file is null ? new TextBuffer() : TextBuffer.Load(file, out err);

            Application.Init(driver!);
            try
            {
                var ed = new NanoEditor(buf, file, opt);
                if (gotoLine > 0) ed.GotoPosition(gotoLine, gotoCol);
                if (err is not null) ed.SetStatus("Error reading " + file + ": " + err);
                else if (file is not null && buf.ExistedOnDisk) ed.SetStatus($"Read {buf.LineCount} line{(buf.LineCount == 1 ? "" : "s")}");
                else if (file is not null) ed.SetStatus("New File");
                Application.Run(ed);
            }
            finally
            {
                Application.Shutdown();
            }
            return 0;
        }

        private static void ApplyShort(char c, Options opt)
        {
            switch (c)
            {
                case 'E': opt.TabsToSpaces = true; break;
                case 'i': opt.AutoIndent = true; break;
                case 'c': opt.ConstantShow = true; break;
                case 'l': opt.LineNumbers = true; break;
                case 'v': opt.ReadOnly = true; break;
                case 's': opt.CaseSensitive = true; break;
            }
        }

        private static CursorStyle? ParseCursor(string s) =>
            s.Trim().ToLowerInvariant().Replace("-", "").Replace(" ", "") switch
            {
                "default" or "terminal" => CursorStyle.Default,
                "block" or "blinkingblock" or "blink" => CursorStyle.BlinkingBlock,
                "steadyblock" or "solidblock" => CursorStyle.SteadyBlock,
                "bar" or "blinkingbar" or "line" => CursorStyle.BlinkingBar,
                "steadybar" or "solidbar" => CursorStyle.SteadyBar,
                "underline" or "blinkingunderline" => CursorStyle.BlinkingUnderline,
                "steadyunderline" => CursorStyle.SteadyUnderline,
                "hidden" or "none" => CursorStyle.Hidden,
                _ => null,
            };

        private static void ParseGoto(string a, ref int line, ref int col)
        {
            string body = a[1..];
            var parts = body.Split(',', 2);
            if (int.TryParse(parts[0], out int l)) line = l;
            if (parts.Length > 1 && int.TryParse(parts[1], out int c)) col = c;
        }

        private static int Smoke()
        {
            try
            {
                Application.Init();
                var ed = new NanoEditor(new TextBuffer(), null, new Options());
                Application.AddTimeout(TimeSpan.FromMilliseconds(120), () => { ed.RequestStop(); return false; });
                Application.Run(ed);
                Application.Shutdown();
                Console.WriteLine("smoke-ok");
                return 0;
            }
            catch (Exception e)
            {
                try { Application.Shutdown(); } catch { }
                Console.Error.WriteLine("smoke-fail: " + e);
                return 1;
            }
        }

        private static void PrintHelp()
        {
            Console.WriteLine(
@"Usage: nanosharp [OPTIONS] [+LINE[,COLUMN]] [FILE]

A tiny, fast, self-contained nano-style text editor for the terminal.

Options:
  -T <n>, --tabsize=<n>   Set width of a tab (default 8)
  -E, --tabstospaces      Convert typed tabs to spaces
  -i, --autoindent        Automatically indent new lines
  -c, --constantshow      Constantly show the cursor position
  -l, --linenumbers       Show line numbers in a left gutter
  -v, --view              Open the file read-only (view mode)
  -s, --casesensitive     Make searching case-sensitive
  --unix | --dos | --mac  Force the line-ending style when writing
  --cursor <style>        Cursor shape (default: block). One of: block, steadyblock,
                          bar, steadybar, underline, hidden, or default (terminal's own)
  -h, --help              Show this help and exit
  -V, --version           Show version and exit

Keys (inside the editor):
  ^O Write Out   ^X Exit        ^W Where Is    ^\ Replace
  ^K Cut line    ^U Paste       ^/ or ^_ Go To Line
  ^A Home  ^E End  ^Y/^V PgUp/PgDn  ^D Delete  ^C Location  ^G Help
  M-U Undo  M-E Redo  M-A Mark  M-N line numbers  M-I autoindent
  Esc acts as Meta (M-); arrows, Home/End, PgUp/PgDn, Backspace, Delete work too.");
        }
    }
}
