using System.IO;
using System.Windows;
using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.DatabaseDocumentation;
using FireStudio.App.Resources;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.DatabaseDocumentation;

public sealed class DatabaseDocumentationViewModelTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("firestudio-documentation-test-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static DatabaseDocumentationViewModel Document(FakeSession attachment, FakeDialogService dialogs) =>
        new(new ActiveConnection(new FakeSession { Another = attachment }, null), "Example inventory", dialogs);

    [Fact]
    public async Task RefreshBuildsNewHtmlAndHtmlRemainsAvailableWithoutThePdfRuntime()
    {
        var attachment = new FakeSession().WithObjects(DatabaseObjectType.Role, "FIRST_ROLE");
        var path = Path.Combine(_directory, "report.html");
        var dialogs = new FakeDialogService { FileToSave = path };
        using var vm = Document(attachment, dialogs);

        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Contains("FIRST_ROLE", vm.Html);
        var firstReport = vm.Html;
        attachment.WithObjects(DatabaseObjectType.Role, "SECOND_ROLE");
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Contains("SECOND_ROLE", vm.Html);
        Assert.DoesNotContain("FIRST_ROLE", vm.Html);
        Assert.Equal(2, attachment.DisposeCount);

        vm.SetPreview(firstReport, _ => Task.FromResult(true));
        Assert.False(vm.SavePdfCommand.CanExecute(null));
        vm.SetPreview(vm.Html, null, Strings.DatabaseDocs_RuntimeMissing);
        Assert.Equal(Strings.DatabaseDocs_RuntimeMissing, vm.PreviewError);
        Assert.True(vm.SaveHtmlCommand.CanExecute(null));
        Assert.False(vm.SavePdfCommand.CanExecute(null));
        await vm.SaveHtmlCommand.ExecuteAsync(null);
        Assert.Equal(vm.Html, await File.ReadAllTextAsync(path, Token));
        Assert.Equal([path], Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task ErrorsAndCancellationLeaveNoOldReportAndAllowRetry()
    {
        var attachment = new FakeSession { ListFailure = new CoreException("Catalog unavailable", CoreErrorKind.Database) };
        using var vm = Document(attachment, new FakeDialogService());
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Catalog unavailable", vm.Error);
        Assert.False(vm.SaveHtmlCommand.CanExecute(null));

        attachment.ListFailure = null;
        attachment.ListGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var loading = vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.IsLoading);
        vm.CancelCommand.Execute(null);
        await loading;
        Assert.Null(vm.Html);
        Assert.Null(vm.Error);
        Assert.Equal(Strings.DatabaseDocs_Cancelled, vm.Status);

        attachment.ListGate = null;
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.SaveHtmlCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PdfFailureOrClosePreservesExistingOutput(bool close)
    {
        var path = Path.Combine(_directory, "report.pdf");
        await File.WriteAllTextAsync(path, "original", Token);
        var dialogs = new FakeDialogService { FileToSave = path };
        using var vm = Document(new FakeSession(), dialogs);
        await vm.RefreshCommand.ExecuteAsync(null);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.SetPreview(vm.Html, async temporary =>
        {
            await File.WriteAllTextAsync(temporary, "browser output", Token);
            writing.TrySetResult();
            await finish.Task.WaitAsync(Token);
            return close;
        });

        var saving = vm.SavePdfCommand.ExecuteAsync(null);
        try
        {
            await writing.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.False(vm.SaveHtmlCommand.CanExecute(null));
            Assert.False(vm.RefreshCommand.CanExecute(null));
            if (close)
                vm.Dispose();
        }
        finally
        {
            finish.TrySetResult();
            await saving;
        }

        Assert.Equal("original", await File.ReadAllTextAsync(path, Token));
        Assert.Equal([path], Directory.GetFiles(_directory));
        Assert.Equal(close ? null : Strings.DatabaseDocs_PrintFailed, vm.Error);
    }

    [Fact]
    public async Task HtmlWriteErrorIsShownAndDoesNotLeaveATemporaryFile()
    {
        var path = Path.Combine(_directory, "directory.html");
        Directory.CreateDirectory(path);
        using var vm = Document(new FakeSession(), new FakeDialogService { FileToSave = path });
        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.SaveHtmlCommand.ExecuteAsync(null);
        Assert.NotEmpty(vm.Error!);
        Assert.True(Directory.Exists(path));
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData(AppTheme.Merlot)]
    [InlineData(AppTheme.Linen)]
    public void ThemedDocumentBindsRefreshAndBothExportCommands(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        using var vm = Document(new FakeSession(), new FakeDialogService());
        var view = new DatabaseDocumentationView { DataContext = vm };
        var host = new Border { Width = 900, Height = 650, Child = view };
        ControlGalleryTests.ApplyTheme(host.Resources, theme);
        host.Measure(new Size(900, 650));
        host.Arrange(new Rect(0, 0, 900, 650));
        host.UpdateLayout();

        Assert.Same(vm.RefreshCommand, ((Button)view.FindName("RefreshButton")).Command);
        Assert.Same(vm.SaveHtmlCommand, ((Button)view.FindName("SaveHtmlButton")).Command);
        Assert.Same(vm.SavePdfCommand, ((Button)view.FindName("SavePdfButton")).Command);
        Assert.Empty(errors.Messages);
    });
}
