using System.Globalization;
using System.IO;
using System.Text;
using FireStudio.App.Resources;
using FireStudio.App.Shell;
using FireStudio.Bridge;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FireStudio.App.Features.BlobEditor;

// The blob viewer/editor dialog for one cell: text values as editable text, binary values as an
// image preview (when they hold one) and a hex dump, and loading from or saving to a file. The
// new value is only used if the dialog is closed with OK (see IsChanged and Value).
public sealed partial class BlobEditorViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;

    public BlobEditorViewModel(IDialogService dialogs, ResultColumn column, object? value, bool canEdit)
    {
        _dialogs = dialogs;
        ColumnName = column.Name;
        TypeName = column.TypeName;
        IsText = column.Kind == ResultColumnKind.Text;
        Value = value;

        // A value this long was probably cut off when loaded; saving it would lose the rest.
        IsPartiallyLoaded = ByteLength(value) >= BlobContent.MaxLoadedBytes;
        IsReadOnly = !canEdit || IsPartiallyLoaded;
        _text = value as string ?? string.Empty;
    }

    public string ColumnName { get; }

    public string TypeName { get; }

    public string Title => string.Format(CultureInfo.CurrentCulture, Strings.Blob_Title, ColumnName, TypeName);

    // Text columns (CHAR, VARCHAR, text BLOBs) are edited as text; everything else as bytes.
    public bool IsText { get; }

    public bool IsBinary => !IsText;

    public bool IsReadOnly { get; }

    public bool IsEditable => !IsReadOnly;

    public bool IsPartiallyLoaded { get; }

    // The current value: string for text columns, byte[] for binary ones, null for NULL.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNull), nameof(Bytes), nameof(SizeText), nameof(ImageFormat), nameof(IsImage),
        nameof(HexDump), nameof(HexDumpNote), nameof(TextPlaceholder), nameof(BinaryPlaceholder))]
    [NotifyCanExecuteChangedFor(nameof(SaveToFileCommand), nameof(SetNullCommand))]
    public partial object? Value { get; private set; }

    // True once the user changed the value, so OK has something to apply.
    [ObservableProperty]
    public partial bool IsChanged { get; private set; }

    public bool IsNull => Value is null;

    public string TextPlaceholder => IsNull
        ? (IsEditable ? Strings.Blob_TextPlaceholderNull : Strings.Blob_Null)
        : (IsEditable ? Strings.Blob_TextPlaceholderEmpty : string.Empty);

    public string BinaryPlaceholder => IsNull
        ? (IsEditable ? Strings.Blob_BinaryPlaceholderNull : Strings.Blob_Null)
        : string.Empty;

    public byte[]? Bytes => Value as byte[];

    // The editable text of a text value. Typing into an empty (NULL) value makes it non-NULL.
    private string _text;

    public string Text
    {
        get => _text;
        set
        {
            if (IsReadOnly || !SetProperty(ref _text, value))
                return;
            SetValue(value);
        }
    }

    // "12,345 bytes", "1,024 characters (1,030 bytes)" or "NULL".
    public string SizeText => Value switch
    {
        null => Strings.Blob_Null,
        string s => string.Format(CultureInfo.CurrentCulture, Strings.Blob_TextSize, s.Length, Encoding.UTF8.GetByteCount(s)),
        byte[] b => string.Format(CultureInfo.CurrentCulture, Strings.Blob_BinarySize, b.Length),
        _ => string.Empty,
    };

    public string? ImageFormat => Bytes is { } bytes ? BlobContent.DetectImageFormat(bytes) : null;

    public bool IsImage => ImageFormat is not null;

    public string HexDump => Bytes is { } bytes ? BlobContent.HexDump(bytes) : string.Empty;

    // Says when the dump shows only the start of the value.
    public string? HexDumpNote => Bytes is { Length: > BlobContent.MaxHexDumpBytes } bytes
        ? string.Format(CultureInfo.CurrentCulture, Strings.Blob_HexTruncated, BlobContent.MaxHexDumpBytes, bytes.Length)
        : null;

    // Why the last file operation failed.
    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    [RelayCommand(CanExecute = nameof(IsEditable))]
    private void LoadFromFile()
    {
        if (_dialogs.PickFileToOpen(Strings.Blob_LoadTitle) is not { } path)
            return;

        try
        {
            var bytes = File.ReadAllBytes(path);
            if (IsText)
            {
                _text = BlobContent.DecodeText(bytes);
                OnPropertyChanged(nameof(Text));
                SetValue(_text);
            }
            else
            {
                SetValue(bytes);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(HasValue))]
    private void SaveToFile()
    {
        var suggested = ColumnName + (ImageFormat is { } format ? "." + format.ToLowerInvariant() : IsText ? ".txt" : ".bin");
        if (_dialogs.PickFileToSave(Strings.Blob_SaveTitle, suggested) is not { } path)
            return;

        try
        {
            if (Value is string text)
                File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            else if (Value is byte[] bytes)
                File.WriteAllBytes(path, bytes);
            ErrorMessage = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSetNull))]
    private void SetNull()
    {
        _text = string.Empty;
        OnPropertyChanged(nameof(Text));
        SetValue(null);
    }

    private bool HasValue() => Value is not null;

    private bool CanSetNull() => IsEditable && Value is not null;

    private void SetValue(object? value)
    {
        Value = value;
        IsChanged = true;
        ErrorMessage = null;
    }

    private static long ByteLength(object? value) => value switch
    {
        byte[] bytes => bytes.Length,
        string text => Encoding.UTF8.GetByteCount(text),
        _ => 0,
    };
}
