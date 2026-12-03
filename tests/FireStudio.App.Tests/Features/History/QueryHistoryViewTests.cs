using System.IO;
using System.Windows.Controls;
using FireStudio.App.Features.History;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireStudio.App.Tests.Features.History;

// Builds the real query history panel in each theme with entries of every outcome. Fails on binding
// errors; the images go to gallery/<theme>-query-history.png for review.
public sealed class QueryHistoryViewTests
{
    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void QueryHistory_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var folder = Path.Combine(Path.GetTempPath(), $"firestudio-history-view-{Guid.NewGuid():N}");
        try
        {
            var history = new QueryHistory(Path.Combine(folder, "history.jsonl"), NullLogger<QueryHistory>.Instance);
            history.Add(QueryHistoryTests.Entry("select first_name, last_name, hire_date\n  from employee\n where dept_no = 600", count: 2));
            history.Add(QueryHistoryTests.Entry("update orders set status = 'SHIPPED' where id = 7", outcome: QueryOutcome.Affected, count: 1));
            history.Add(QueryHistoryTests.Entry("create user ann password 'secret'", outcome: QueryOutcome.Executed, count: null));
            history.Add(QueryHistoryTests.Entry("select * from ordrs", outcome: QueryOutcome.Failed, count: null) with { Error = "Table unknown ORDRS" });
            history.Add(QueryHistoryTests.Entry("select count(*) from big", outcome: QueryOutcome.Cancelled, count: null));
            var panel = new QueryHistoryViewModel(history);

            var view = new QueryHistoryView { Width = 900, Height = 300 };
            var border = new Border { Child = view };
            border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
            border.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
            border.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
            border.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
            ControlGalleryTests.ApplyTheme(border.Resources, theme);
            view.DataContext = panel;

            ControlGalleryTests.Save(border, $"{theme}-query-history.png");

            Assert.Equal(5, ((ListBox)view.FindName("EntryList")).Items.Count);
            Assert.Empty(errors.Messages);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    });
}
