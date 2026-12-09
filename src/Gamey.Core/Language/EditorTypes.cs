using Gamey.Core.Recipes;

namespace Gamey.Core.Language;

// Everything in Gamey.Core.Language counts lines and columns from 0, like editors do (the resolver's Diagnostic counts lines from 1).

/// <summary>A replacement in the document that fixes a problem ("Change 'env' to 'environment'").</summary>
public sealed record TextFix(string Title, int Line, int StartColumn, int EndColumn, string NewText);

/// <summary>A problem at a place in the open document. <see cref="EndColumn"/> -1 means "to the end of the line".</summary>
public sealed record EditorDiagnostic(Severity Severity, string Message, int Line, int Column, int EndColumn, string Source,
    string? Hint = null, TextFix? Fix = null);

public enum ItemKind { Key, Value, Feature, Recipe, Runtime, Patch, Engine, Test, Option, Placeholder, Snippet }

/// <summary>One completion suggestion. <see cref="Insert"/> is a snippet (with $1 / ${1:text} stops) when <see cref="IsSnippet"/>.</summary>
public sealed record CompletionEntry(string Label, ItemKind Kind, string? Detail, string? Documentation, string Insert, bool IsSnippet,
    int ReplaceStart, int ReplaceEnd, string? SortText = null);

/// <summary>A place in a file (0-based line).</summary>
public sealed record FileLocation(string File, int Line);

/// <summary>A short note shown at the end of a line (a feature's description after `- feature: metal`).</summary>
public sealed record LineHint(int Line, int Column, string Label, string? Tooltip);

/// <summary>A name that points at another file (`- feature: metal`): where it is (0-based line, column, length), what it is, and the file (null when missing).</summary>
public sealed record FileLink(int Line, int Start, int Length, string Kind, string Name, string? File);

/// <summary>A button above a code block: its line (0-based), title and command, and what the editor needs to find and open the block.</summary>
public sealed record BlockLens(int Line, string Title, string Command, string Key, int Occurrence, string LanguageId, string Extension,
    string Name, string? Arch, string Kind);
