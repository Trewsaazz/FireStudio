using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FireStudio.App.Connections;
using FireStudio.App.Features.DatabaseDocumentation;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace FireStudio.App.Tests.Features.DatabaseDocumentation;

public sealed class DatabaseDocumentationPdfTests
{
    [Fact]
    public void WebViewPreviewSavesTheSameReportAsHtmlAndPdfAndCleansUp()
    {
        try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException) { Assert.Skip("Microsoft Edge WebView2 Runtime is unavailable."); }
        var token = TestContext.Current.CancellationToken;
        Sta.Run(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            try
            {
                var test = ExerciseDocumentAsync(token);
                var frame = new DispatcherFrame();
                test.GetAwaiter().OnCompleted(() => frame.Continue = false);
                Dispatcher.PushFrame(frame);
                test.GetAwaiter().GetResult();
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        });
    }

    private static async Task ExerciseDocumentAsync(CancellationToken token)
    {
        var path = Path.Combine(ControlGalleryTests.OutputDirectory, "database-documentation");
        Directory.CreateDirectory(path);
        var dialogs = new FakeDialogService();
        var catalog = Catalog();
        using var connection = new FakeSession { Another = catalog };
        using var vm = new DatabaseDocumentationViewModel(new ActiveConnection(connection, null), "Warehouse catalogue — Café Δ 日本語", dialogs);
        var view = new DatabaseDocumentationView { DataContext = vm };
        var window = new Window { Content = view, Width = 900, Height = 680, Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
        ControlGalleryTests.ApplyTheme(window.Resources, AppTheme.Linen);
        window.Show();
        try
        {
            await vm.RefreshCommand.ExecuteAsync(null);
            Assert.NotNull(vm.Html);
            await WaitForPreviewAsync(vm, token);

            var host = (Border)view.FindName("PreviewHost");
            var browser = Assert.IsType<WebView2>(host.Child);
            var temporaryHtml = new Uri(browser.CoreWebView2.Source).LocalPath;
            Assert.Equal(vm.Html, await File.ReadAllTextAsync(temporaryHtml, token));
            Assert.False(browser.CoreWebView2.Settings.IsScriptEnabled);
            browser.CoreWebView2.Navigate(new Uri(temporaryHtml).AbsoluteUri + "#procedures");
            using (var navigation = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                navigation.CancelAfter(TimeSpan.FromSeconds(10));
                while (new Uri(browser.CoreWebView2.Source).Fragment != "#procedures")
                    await Task.Delay(30, navigation.Token);
            }

            var htmlFile = Path.Combine(path, "warehouse-catalogue.html");
            dialogs.FileToSave = htmlFile;
            await vm.SaveHtmlCommand.ExecuteAsync(null);
            Assert.Equal(vm.Html, await File.ReadAllTextAsync(htmlFile, token));

            var pdfFile = Path.Combine(path, "warehouse-catalogue.pdf");
            dialogs.FileToSave = pdfFile;
            await vm.SavePdfCommand.ExecuteAsync(null);
            Assert.Null(vm.Error);
            var pdf = await File.ReadAllBytesAsync(pdfFile, token);
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));

            catalog.WithObjects(DatabaseObjectType.Role, "NEW_STOCK_READER");
            await vm.RefreshCommand.ExecuteAsync(null);
            await WaitForPreviewAsync(vm, token);
            var refreshedBrowser = Assert.IsType<WebView2>(host.Child);
            var refreshedPath = new Uri(refreshedBrowser.CoreWebView2.Source).LocalPath;
            Assert.NotEqual(temporaryHtml, refreshedPath);
            Assert.Contains("NEW_STOCK_READER", await File.ReadAllTextAsync(refreshedPath, token));

            await vm.StopAsync();
            Assert.False(File.Exists(temporaryHtml));
            Assert.False(Directory.Exists(Path.GetDirectoryName(temporaryHtml)));
            Assert.False(Directory.Exists(Path.GetDirectoryName(refreshedPath)));
        }
        finally
        {
            await vm.StopAsync();
            window.Close();
        }
    }

    private static async Task WaitForPreviewAsync(DatabaseDocumentationViewModel vm, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        while (!vm.SavePdfCommand.CanExecute(null) && vm.PreviewError is null)
            await Task.Delay(30, timeout.Token);
        Assert.Null(vm.PreviewError);
    }

    private static FakeSession Catalog()
    {
        var schema = new FakeSession().WithObjects(DatabaseObjectType.Table, "PRODUCT", "STOCK_BALANCE")
            .WithObjects(DatabaseObjectType.Procedure, "RECOUNT_STOCK");
        schema.Definitions["PRODUCT"] = Table("PRODUCT",
            [Column("PRODUCT_ID", "Stable identifier"), Column("REGION_ID", "Warehouse region")]);
        var stock = Table("STOCK_BALANCE", [Column("PRODUCT_ID", "Link to the product catalogue"), Column("REGION_ID", "Warehouse region"),
            .. Enumerable.Range(1, 68).Select(index => Column($"LOT_ATTRIBUTE_{index:00}",
                index == 68 ? "Final column description" : "Cycle-count verification and labelling for incoming stock."))]);
        stock.ForeignKeys = [new()
        {
            Name = "FK_STOCK_PRODUCT", Columns = ["PRODUCT_ID", "REGION_ID"], ReferencedTable = "PRODUCT",
            ReferencedColumns = ["PRODUCT_ID", "REGION_ID"], OnDelete = "NO ACTION", OnUpdate = "NO ACTION",
        }];
        schema.Definitions[stock.Name] = stock;
        schema.Definitions["RECOUNT_STOCK"] = new ProcedureDefinition
        {
            Name = "RECOUNT_STOCK", Description = "Cycle audit · naïve count · 日本語", Inputs = [], Outputs = [],
            Source = "begin\n" + string.Concat(Enumerable.Range(1, 40).Select(index => $"    -- Step {index}: verify the quantity against the warehouse count and note any discrepancy.\n"))
                + "    -- End of recount procedure.\nend",
        };
        return schema;

        static FireStudio.Bridge.ColumnDefinition Column(string name, string note) => new() { Name = name, DataType = "INTEGER", NotNull = true, Description = note };
        static TableDefinition Table(string name, IReadOnlyList<FireStudio.Bridge.ColumnDefinition> columns) => new()
        {
            Name = name, Description = "Reference for the warehouse inventory and cycle-count reconciliation.",
            Columns = columns, PrimaryKey = ["PRODUCT_ID", "REGION_ID"], Checks = [], UniqueKeys = [], ForeignKeys = [],
        };
    }
}
