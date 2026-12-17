<p align="center">
  <img src="docs/logo.png" width="96" alt="Sharp logo">
</p>

<h1 align="center">Sharp</h1>

<p align="center">
  <b>You don't need a whole workspace to write down a thought.</b><br>
  A tiny markdown notes app for Windows. Opens in a blink, saves as you type.
</p>

https://github.com/user-attachments/assets/a5d9a6f9-250b-4b22-874c-292fa55065e4

<p align="center">
  <a href="https://github.com/sponsors/marotherwise"><img src="docs/sharp-sponsor.png" width="730" alt="Sponsor Sharp on GitHub"></a>
</p>

## Why

Big apps are great for big projects. Most notes are small: a list, an idea, a link you'll need tomorrow. Sharp is for those. It's a single 260 KB program, it starts instantly, and every note is a plain `.md` file on your own PC that any editor can open.

## What it does

- Markdown that renders as you type: headings, **bold**, *italic*, lists, checkboxes, quotes, `code`, tables
- **Ctrl+/** flips between styled text and raw markdown
- Fenced code blocks get syntax colours; Enter and Tab keep the indent, closing brackets line up, **Ctrl+E** makes or removes a block, **Ctrl+Shift+C** copies it
- Open text and source files directly, or start a code file with **Ctrl+Shift+N**. No Markdown fences needed.
- Paste or drop pictures into a note, drag a corner to resize
- Find and replace inside a note, search across all notes
- Arabic and other right-to-left writing: each line runs the way you write it, and search finds Arabic with or without its vowel marks
- Pin the notes you keep coming back to
- Stays in the tray, **Ctrl+Alt+N** opens it from anywhere
- Optional grammar fix for English that runs on your PC (see below)
- Optional backup of your notes to a private GitHub repo
- No account, no cloud, nothing running in the background unless you want it

## Get it

Download the installer or `Sharp.exe` from [Releases](https://github.com/marotherwise/sharp/releases) and run it. The installer adds a Start Menu shortcut and an uninstaller; it can also add a desktop shortcut and start Sharp in the tray when you sign in. Your notes stay in `%APPDATA%\Sharp`.

Or build it yourself. Sharp only needs the C# compiler that already ships with Windows (.NET Framework 4.x), so there's nothing to install:

```
build.cmd
```

To build the installer too, install [Inno Setup 6](https://jrsoftware.org/isdl.php) and run:

```
build-installer.cmd
```

Runs on Windows 10 and 11.

## Open with Sharp

Turn on **Open with Sharp** in Settings to add it to File Explorer's right-click menu for text and code files. On Windows 10 it appears in the classic right-click menu; on Windows 11 it is added to the main right-click menu as well as **Show more options**. It only affects your account and doesn't change your default editors. Turn it off before moving or deleting `Sharp.exe`.

The Windows 11 main-menu entry is a native `IExplorerCommand` (`packaging\SharpMenu.dll`) registered through a per-user sparse package. Sharp stages the command and a copy of `Sharp.exe` in `%LOCALAPPDATA%\Sharp\Shell` and asks Windows to register the package. The bundled `Sharp.Sparse.msix` is locally signed with a self-signed certificate; enabling the switch imports that public certificate into your current user's Trusted People store so Windows accepts the package. Nothing is installed for other users or as an administrator. If you rebuild the package with `packaging\Build-SharpShell.ps1 -TrustCertificate` (requires the Windows SDK), turn **Open with Sharp** off and on again. Sharp also looks for a signed `Sharp.Sparse.msix` beside `Sharp.exe` or in `packaging\`. If File Explorer does not refresh the main menu immediately, restart File Explorer or sign out and back in.

Press **Ctrl+O** to open a file from Sharp, or click the **<>** button to start a code file. Sharp picks the language from the filename. Use the language menu to switch syntax colours and indentation, or choose **Plain text**.

Files open in their own windows, outside your notes and backups. They don't autosave or run grammar fixes. **Ctrl+S** saves the file; **Ctrl+Shift+S** saves it under another name.

## Grammar fix

Turn it on in Settings. Sharp downloads a small AI model once (about 1.3 GB) and from then on fixes each sentence as you type: when you finish it, press Enter, or pause at the end of a line. It fixes spelling, grammar, punctuation and wrong words, and keeps your own wording and tone. The fixed text glows for a moment; **Undo** on the hint at the bottom, or Ctrl+Z, puts your words back. Code, links, tables and styled text are left alone.

It reads the text just before the sentence, so names and words you already used are spelled the same way. It keeps your English as you write it: colour stays colour, color stays color. A fix never puts in a word that isn't English or a name you didn't write: Sharp checks every fix against the [English Speller Database](https://github.com/en-wl/wordlist) word list first.

The model runs offline on your own PC, so your text never leaves it. It's Sharp's own model: [Qwen3.5-2B](https://huggingface.co/Qwen/Qwen3.5-2B) (Apache-2.0) fine-tuned for fixing text, taught by [Qwen3.5-9B](https://huggingface.co/Qwen/Qwen3.5-9B) on notes in British, American, Australian, Canadian, Indian and Irish English and sentences from [C4_200M](https://github.com/google-research-datasets/C4_200M-synthetic-dataset-for-grammatical-error-correction), running on [llama.cpp](https://github.com/ggml-org/llama.cpp) (MIT). It needs a few seconds the first time and about a second per sentence after that. Every downloaded file is checked against a fixed SHA-256. The `model\llm` folder has the scripts that trained it.

## Shortcuts

| Keys                 | Does                              |
| -------------------- | --------------------------------- |
| Ctrl+N               | New note                          |
| Ctrl+P               | Search all notes                  |
| Ctrl+F               | Find (and replace) in this note   |
| Ctrl+/               | Styled text or raw markdown       |
| Ctrl+B / I / E       | Bold, italic, code                |
| Ctrl+Shift+C         | Copy code block                   |
| Ctrl+H               | Heading                           |
| Ctrl+Shift+L         | List                              |
| Ctrl+Enter           | Checkbox                          |
| Ctrl+K               | Link                              |
| Ctrl+S               | Save a copy as a file             |
| Ctrl+Plus / Minus    | Text size                         |
| Ctrl+PageUp / Down   | Previous / next note              |
| Ctrl+Alt+N           | Show or hide Sharp from anywhere  |

## Your notes

Everything lives in `%APPDATA%\Sharp`:

```
notes\    one .md file per note
media\    pictures you added
trash\    deleted notes (Undo brings them back)
```

Nothing leaves your PC unless you turn on the GitHub backup in Settings. That uses your own `gh` login and pushes to a repo you choose.

## Project layout

```
src\       the app, one file per part (editor, sidebar, markdown, sync...)
native\    native IExplorerCommand used by the Windows 11 context menu
packaging\ sparse package manifest, build script and the prebuilt native command
model\     training and export scripts for the grammar model
assets\    icons, manifest and the welcome note
tools\     the script that draws the logo
build.cmd            builds Sharp.exe
build-installer.cmd  builds Sharp.exe and dist\Sharp-Setup-*.exe
installer.iss        Inno Setup script for the installer
```

## Say hi

Sharp is made by [marotherwise](https://github.com/marotherwise). If it makes your day a little easier, a ⭐ on this repo means a lot.

Found a bug or have an idea? [Open an issue](https://github.com/marotherwise/sharp/issues).

## License

[MIT](LICENSE)
