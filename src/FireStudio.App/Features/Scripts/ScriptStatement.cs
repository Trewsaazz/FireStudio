namespace FireStudio.App.Features.Scripts;

// One statement read from a script, and where it is. Text runs from its first token to its last
// (leading comments and the terminator left out). Start and Stop are character offsets in the
// source (plus the source's base offset): Start where Text begins, Stop just past its terminator.
// Line and Column (both from 1) are where Text begins. File is the file it came from, or null for
// text typed in an editor.
public sealed record ScriptStatement(string Text, long Start, long Stop, int Line, int Column, string? File)
{
    internal long? ByteStop { get; init; }
}
