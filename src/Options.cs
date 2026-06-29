using Terminal.Gui.Drivers;

namespace NanoSharp;

/// <summary>Runtime-configurable options. Every field maps to a CLI flag and most to a runtime toggle.</summary>
public sealed class Options
{
    public const string Version = "1.0";

    // --cursor <style>. Stylistic default: a blinking block. Use --cursor default for the
    // terminal's own cursor (true nano behavior).
    public CursorStyle Cursor = CursorStyle.BlinkingBlock;

    public int TabSize = 8;            // -T / --tabsize
    public bool TabsToSpaces = false;  // -E / --tabstospaces
    public bool AutoIndent = false;    // -i / --autoindent      (toggle: M-I)
    public bool ConstantShow = false;  // -c / --constantshow    (toggle: M-C)
    public bool LineNumbers = false;   // -l / --linenumbers     (toggle: M-N)
    public bool ReadOnly = false;      // -v / --view
    public bool CaseSensitive = false; // -s / --casesensitive   (default: insensitive, like nano)
    public NewlineMode? NewlineOverride = null; // --unix/--dos/--mac
}
