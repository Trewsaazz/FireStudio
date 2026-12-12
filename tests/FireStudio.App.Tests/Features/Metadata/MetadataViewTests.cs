using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FireStudio.App.Features.Metadata;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.Metadata;

public sealed class MetadataViewTests
{
    private const string Script = "CREATE TABLE CUSTOMER (ID INTEGER);\nCOMMENT ON TABLE CUSTOMER IS 'café · 水';\n";

    [Fact]
    public async Task SaveAs_WritesUtf8AfterTheScriptIsReady()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("firestudio-ddl-save-");
        try
        {
            var path = Path.Combine(directory.FullName, "metadata.sql");
            var dialogs = new FakeDialogService();
            using var session = new FakeSession { ExtractMetadata = _ => Task.FromResult(Script) };
            using var preview = new MetadataViewModel(dialogs, session, "test", null);
            Assert.False(preview.SaveAsCommand.CanExecute(null));
            await preview.LoadAsync();
            Assert.True(preview.SaveAsCommand.CanExecute(null));
            await preview.SaveAsCommand.ExecuteAsync(null);
            Assert.Empty(directory.GetFiles());

            dialogs.FileToSave = path;
            await File.WriteAllTextAsync(path, "previous script", token);
            await preview.SaveAsCommand.ExecuteAsync(null);
            Assert.Equal(Encoding.UTF8.GetBytes(Script), await File.ReadAllBytesAsync(path, token));
            Assert.Single(directory.GetFiles());
            Assert.Equal(Strings.Metadata_Saved, preview.Status);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Preview_DiscardsLateResultsAndReportsExtractionErrors()
    {
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new FakeSession { ExtractMetadata = _ => pending.Task };
        using var preview = new MetadataViewModel(new FakeDialogService(), session, "test", null);
        var load = preview.LoadAsync();
        preview.Cancel();
        pending.SetResult(Script);
        await load;
        Assert.Null(preview.Sql);
        Assert.False(preview.SaveAsCommand.CanExecute(null));

        const string failure = "Unable to read metadata";
        session.ExtractMetadata = _ => Task.FromException<string>(new IOException(failure));
        using var failed = new MetadataViewModel(new FakeDialogService(), session, "test", DatabaseObjectType.Table);
        await failed.LoadAsync();
        Assert.Equal(failure, failed.Error);
        Assert.Null(failed.Status);
        Assert.False(failed.SaveAsCommand.CanExecute(null));
    }

    [Fact]
    public async Task ObjectPreview_CopiesTheWholeScriptAndCanRetryAClipboardFailure()
    {
        using var session = new FakeSession
        {
            ExtractMetadata = _ => Task.FromResult(Script + "CREATE TABLE OTHER (ID INTEGER);\n"),
        };
        using var preview = new MetadataViewModel(new FakeDialogService(), session, "CUSTOMER", DatabaseObjectType.Table);
        Assert.False(preview.CanCopyObjectDdl);
        await preview.LoadAsync();

        Sta.Run(() =>
        {
            using var errors = new BindingErrors();
            string? copied = null;
            var attempts = 0;
            var dialog = new MetadataDialog(preview, text =>
            {
                if (++attempts == 1)
                    throw new ExternalException();
                copied = text;
            }) { ShowActivated = false, Left = -10000, Top = -10000 };
            ControlGalleryTests.ApplyTheme(dialog.Resources, AppTheme.Linen);
            try
            {
                dialog.Show();
                dialog.UpdateLayout();
                var button = Assert.IsType<Button>(dialog.FindName("CopyButton"));
                Assert.True(button.IsVisible && button.IsEnabled);

                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Strings.Metadata_CopyFailed, preview.Error);
                Assert.Null(copied);

                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(preview.Sql, copied);
                Assert.Contains("'café · 水'", copied);
                Assert.DoesNotContain("OTHER", copied);
                Assert.Equal(Strings.Metadata_Copied, preview.Status);
                Assert.Null(preview.Error);

                preview.Cancel();
                dialog.UpdateLayout();
                Assert.False(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, attempts);
            }
            finally
            {
                dialog.Close();
            }
            Assert.Empty(errors.Messages);
        });
    }

    [Theory]
    [InlineData(AppTheme.Linen)]
    [InlineData(AppTheme.Merlot)]
    public void Preview_RendersWithTheActivePalette(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var session = new FakeSession { ExtractMetadata = _ => Task.FromResult(Script) };
        using var preview = new MetadataViewModel(new FakeDialogService(), session, "test", null);
        var dialog = new MetadataDialog(preview) { ShowActivated = false, Left = -10000, Top = -10000 };
        ControlGalleryTests.ApplyTheme(dialog.Resources, theme);
        try
        {
            dialog.Show();
            dialog.UpdateLayout();
            var sql = Assert.IsType<TextBox>(dialog.FindName("SqlBox"));
            var save = Assert.IsType<Button>(dialog.FindName("SaveButton"));
            var copy = Assert.IsType<Button>(dialog.FindName("CopyButton"));
            Assert.Equal(Visibility.Collapsed, sql.Visibility);
            Assert.False(save.IsEnabled);

            preview.LoadAsync().GetAwaiter().GetResult();
            dialog.UpdateLayout();
            Assert.Contains("'café · 水'", sql.Text);
            Assert.True(sql.IsReadOnly);
            Assert.True(save.IsEnabled);
            Assert.Equal(Visibility.Collapsed, copy.Visibility);
            Assert.Equal(Assert.IsType<SolidColorBrush>(sql.FindResource("Brush.Text.Primary")).Color,
                Assert.IsType<SolidColorBrush>(sql.Foreground).Color);
        }
        finally
        {
            dialog.Close();
        }
        Assert.Empty(errors.Messages);
    });
}
