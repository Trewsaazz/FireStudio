using System.IO;
using FireStudio.App.Features.BlobEditor;
using FireStudio.App.Tests.Support;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.BlobEditor;

public sealed class BlobEditorViewModelTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private readonly FakeDialogService _dialogs = new();
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"firestudio-blob-{Guid.NewGuid():N}.bin");

    public void Dispose() => File.Delete(_file);

    private static ResultColumn Binary => new() { Name = "PHOTO", TypeName = "BLOB SUB_TYPE BINARY", Kind = ResultColumnKind.Binary, IsNullable = true };

    private static ResultColumn Text => new() { Name = "NOTES", TypeName = "BLOB SUB_TYPE TEXT", Kind = ResultColumnKind.Text, IsNullable = true };

    [Fact]
    public void BinaryImage_IsDescribed()
    {
        var editor = new BlobEditorViewModel(_dialogs, Binary, Png, canEdit: true);

        Assert.True(editor.IsBinary);
        Assert.True(editor.IsImage);
        Assert.Equal("PNG", editor.ImageFormat);
        Assert.Equal("11 bytes", editor.SizeText);
        Assert.StartsWith("00000000  89 50 4E 47", editor.HexDump);
        Assert.Equal("PHOTO (BLOB SUB_TYPE BINARY)", editor.Title);
        Assert.False(editor.IsChanged);
    }

    [Fact]
    public void LoadFromFile_ReplacesTheBytes()
    {
        File.WriteAllBytes(_file, [1, 2, 3]);
        _dialogs.FileToOpen = _file;
        var editor = new BlobEditorViewModel(_dialogs, Binary, Png, canEdit: true);

        editor.LoadFromFileCommand.Execute(null);

        Assert.Equal(new byte[] { 1, 2, 3 }, editor.Value);
        Assert.False(editor.IsImage);
        Assert.True(editor.IsChanged);
    }

    [Fact]
    public void LoadFromFile_IntoTextColumn_DecodesTheText()
    {
        const string text = "Grüße";
        File.WriteAllText(_file, text);
        _dialogs.FileToOpen = _file;
        var editor = new BlobEditorViewModel(_dialogs, Text, null, canEdit: true);

        editor.LoadFromFileCommand.Execute(null);

        Assert.Equal(text, editor.Value);
        Assert.Equal(text, editor.Text);
    }

    [Fact]
    public void LoadFromFile_Cancelled_ChangesNothing()
    {
        var editor = new BlobEditorViewModel(_dialogs, Binary, Png, canEdit: true);

        editor.LoadFromFileCommand.Execute(null);

        Assert.Same(Png, editor.Value);
        Assert.False(editor.IsChanged);
    }

    [Fact]
    public void LoadFromFile_MissingFile_ShowsTheError()
    {
        _dialogs.FileToOpen = _file; // Never created.
        var editor = new BlobEditorViewModel(_dialogs, Binary, Png, canEdit: true);

        editor.LoadFromFileCommand.Execute(null);

        Assert.NotNull(editor.ErrorMessage);
        Assert.False(editor.IsChanged);
    }

    [Fact]
    public void SaveToFile_WritesTheBytes()
    {
        _dialogs.FileToSave = _file;
        var editor = new BlobEditorViewModel(_dialogs, Binary, Png, canEdit: false);

        editor.SaveToFileCommand.Execute(null);

        Assert.Equal(Png, File.ReadAllBytes(_file));
    }

    [Fact]
    public void TypingText_ChangesTheValue()
    {
        var editor = new BlobEditorViewModel(_dialogs, Text, "old", canEdit: true);

        editor.Text = "new";

        Assert.Equal("new", editor.Value);
        Assert.True(editor.IsChanged);
        Assert.Equal("3 characters (3 bytes as UTF-8)", editor.SizeText);
    }

    [Fact]
    public void SetNull_ClearsTheValue()
    {
        var editor = new BlobEditorViewModel(_dialogs, Binary, Png, canEdit: true);

        editor.SetNullCommand.Execute(null);

        Assert.True(editor.IsNull);
        Assert.True(editor.IsChanged);
        Assert.False(editor.SetNullCommand.CanExecute(null));
        Assert.False(editor.SaveToFileCommand.CanExecute(null));
    }

    [Fact]
    public void ReadOnly_RefusesChanges()
    {
        var editor = new BlobEditorViewModel(_dialogs, Text, "keep", canEdit: false);

        editor.Text = "changed";

        Assert.Equal("keep", editor.Value);
        Assert.False(editor.IsChanged);
        Assert.False(editor.LoadFromFileCommand.CanExecute(null));
        Assert.False(editor.SetNullCommand.CanExecute(null));
    }

    [Fact]
    public void AValueThatMayHaveBeenCutOff_IsReadOnly()
    {
        var editor = new BlobEditorViewModel(_dialogs, Binary, new byte[BlobContent.MaxLoadedBytes], canEdit: true);

        Assert.True(editor.IsPartiallyLoaded);
        Assert.True(editor.IsReadOnly);
        Assert.NotNull(editor.HexDumpNote);
    }
}
