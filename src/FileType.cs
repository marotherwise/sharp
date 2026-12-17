using System;
using System.IO;

namespace Sharp
{
    // Explorer, automatic language selection and Save As share the same list. The first
    // extension is also the scanner's language name, except for plain text and generic code.
    sealed class FileType
    {
        internal readonly string Name, Syntax;
        internal readonly string[] Extensions;

        FileType(string name, string extensions)
        {
            Name = name;
            Extensions = extensions.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Syntax = Extensions.Length == 0 ? "code" : (Extensions[0] == "txt" ? null : Extensions[0]);
        }

        internal static readonly FileType Text = new FileType("Plain text", "txt text log md markdown mdx rst csv tsv nfo");
        internal static readonly FileType Generic = new FileType("Code", "");
        internal static readonly FileType[] All = {
            Text, Generic,
            new FileType("Batch", "bat cmd"),
            new FileType("C", "c h"),
            new FileType("C++", "cpp cc cxx hpp hh hxx"),
            new FileType("C#", "cs csx cake"),
            new FileType("CSS", "css"),
            new FileType("Diff", "diff patch"),
            new FileType("Dockerfile", "dockerfile"),
            new FileType("Go", "go"),
            new FileType("HTML", "html htm xhtml vue svelte"),
            new FileType("INI", "ini cfg conf config properties editorconfig gitconfig env"),
            new FileType("Java", "java"),
            new FileType("JavaScript", "js jsx mjs cjs"),
            new FileType("JSON", "json jsonc json5 jsonl"),
            new FileType("Kotlin", "kt kts"),
            new FileType("Lua", "lua"),
            new FileType("PHP", "php phtml"),
            new FileType("PowerShell", "ps1 psm1 psd1"),
            new FileType("Python", "py pyw pyi"),
            new FileType("Ruby", "rb"),
            new FileType("Rust", "rs"),
            new FileType("SCSS", "scss sass less"),
            new FileType("Shell", "sh bash zsh ksh"),
            new FileType("SQL", "sql"),
            new FileType("Swift", "swift"),
            new FileType("TOML", "toml"),
            new FileType("TypeScript", "ts tsx mts cts"),
            new FileType("XML", "xml svg xaml xsl xslt csproj props targets resx"),
            new FileType("YAML", "yaml yml")
        };

        internal static FileType ForPath(string path)
        {
            string ext = Path.GetExtension(path).TrimStart('.');
            if (ext.Length == 0) ext = Path.GetFileName(path);
            foreach (var type in All)
                foreach (string e in type.Extensions)
                    if (e.Equals(ext, StringComparison.OrdinalIgnoreCase)) return type;
            return Text;
        }
    }
}
