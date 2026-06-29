# nanosharp

A tiny, fast, **self-contained** clone of GNU `nano` for the Windows terminal, written in
C# on .NET 10 using [Terminal.Gui](https://github.com/tui-cs/Terminal.Gui) v2.

It looks and behaves like nano — title bar, edit window, status line, and the familiar
two-row `^G ^O ^W ^K …` shortcut bar — and it opens, edits, searches and saves files.

```
  nanosharp 1.0            myfile.txt                                  Modified
hello world
the quick brown fox
~
[ Wrote 2 lines ]
^G Help    ^O Write Out  ^W Where Is   ^K Cut        ^\ Replace    ^C Location
^X Exit    ^R Read File  ^/ Go To Line ^U Paste      M-U Undo      M-E Redo
```

## Why it's small

The whole point: **don't make someone download 100 MB to edit a text file.**

`publish.ps1` produces **one ~4 MB self-contained native `nanosharp.exe`** — no .NET
runtime to install, no JIT, no side files, instant startup.

How it gets there, layer by layer:

| stage                                              | size      |
| -------------------------------------------------- | --------- |
| NativeAOT, full-trim, self-contained               | ~16.8 MB  |
| + size opt, method-body folding, symbol stripping  | ~16.7 MB  |
| + ~20 runtime feature switches off\*               | ~16.7 MB  |
| − `libonigwrap.dll` (unused regex native dep)      | single exe|
| **+ UPX `--best --lzma` self-extracting pack**     | **~4.1 MB** |

\* Disabled because a text editor never needs them: stack-trace metadata, EventSource,
debugger support, metadata updater, COM interop, invariant timezone, predefined cultures
only, reflection-based JSON, metrics, startup hooks, unsafe encodings, … — see the
`'$(PublishAot)' == 'true'` group in `NanoSharp.csproj`.

UPX compresses the native image to ~25% of its size and decompresses to memory in a few
ms at launch. Pass `./publish.ps1 -NoPack` to skip it — UPX-packed binaries can trip
antivirus/SmartScreen heuristics, so for wide (unsigned) distribution you may prefer the
~16.7 MB uncompressed exe, or code-sign the packed one.

**Want even smaller?** A `win-x64` framework-dependent build (for machines that already
have .NET 10) is a ~300 KB download but not self-contained. The remaining bulk is
Terminal.Gui itself (~12 MB pre-pack); dropping it for a hand-rolled Win32-console UI is
the only way materially below this, at the cost of the library.

## Build & run

```powershell
# Develop / run from source (framework build)
dotnet run --project NanoSharp.csproj -- somefile.txt

# Run the headless test suite (buffer, undo/redo, search, save, key routing)
dotnet run --project NanoSharp.csproj -- --selftest

# Produce the lean single-exe (needs the VS "Desktop development with C++" workload)
./publish.ps1
# -> bin\x64\Release\net10.0\win-x64\publish\nanosharp.exe
```

`publish.ps1` finds your Visual Studio C++ toolchain automatically (NativeAOT links with
the MSVC linker) and prints the final size.

## Command-line options

Every option is a flag; nothing is hard-coded.

```
nanosharp [OPTIONS] [+LINE[,COLUMN]] [FILE]

  -T <n>, --tabsize=<n>   Width of a tab (default 8)
  -E, --tabstospaces      Convert typed tabs into spaces
  -i, --autoindent        Auto-indent new lines
  -c, --constantshow      Constantly show the cursor position
  -l, --linenumbers       Show a line-number gutter
  -v, --view              Open read-only (view mode)
  -s, --casesensitive     Case-sensitive searching (default: insensitive)
  --unix | --dos | --mac  Force the line-ending style when writing
  --driver <name>         Force a Terminal.Gui driver (windows|dotnet|ansi)
  -h, --help              Help
  -V, --version           Version
```

`+LINE,COL` jumps the cursor on open, e.g. `nanosharp +42,5 file.cs`.

## Keys

Modeless, just like nano. `Esc` acts as Meta (`M-`).

| Key            | Action            | Key          | Action                 |
| -------------- | ----------------- | ------------ | ---------------------- |
| `^O`           | Write Out (save)  | `^X`         | Exit                   |
| `^W`           | Where Is (search) | `M-W`        | Search again           |
| `^\`           | Replace           | `^/` / `^_`  | Go To Line[,Col]       |
| `^K`           | Cut line / region | `^U`         | Paste (uncut)          |
| `M-A` / `^6`   | Set/unset mark    | `^C`         | Show cursor location   |
| `^A` / `^E`    | Home / End        | `^Y` / `^V`  | Page Up / Page Down    |
| `^D`           | Delete char       | `^R`         | Read (insert) a file   |
| `M-U` / `M-E`  | Undo / Redo       | `^L`         | Refresh                |
| `M-N`          | Toggle line nums  | `M-I`        | Toggle auto-indent     |
| `M-C`          | Toggle const. pos | `M-D` / `M-M`| DOS / Mac line endings |

Arrows, `Home`/`End`, `PgUp`/`PgDn`, `Backspace`, `Delete`, `Tab`, and `Ctrl+←/→`
(word motion) all work as expected.

## Performance notes

- The document is a flat list of lines: O(1) random access, so rendering only ever
  touches the visible window (height × width cells), not the whole file.
- Per-keystroke edits are O(line length); the screen is only redrawn when something
  changes (`SetNeedsDraw`).
- Undo/redo is operation-based (insert/delete records with typing coalescing) — no
  whole-file snapshots.
- No regex, no reflection, no JSON in the app code — keeps it AOT-clean and fast.

## Layout

```
src/TextBuffer.cs   Document model: lines, edits, undo/redo, load/save, search
src/NanoEditor.cs   The full-screen view: rendering, scrolling, keys, prompts
src/Options.cs      Runtime-configurable options
src/Program.cs      CLI parsing + app lifecycle
src/SelfTest.cs     Headless tests (--selftest)
```
