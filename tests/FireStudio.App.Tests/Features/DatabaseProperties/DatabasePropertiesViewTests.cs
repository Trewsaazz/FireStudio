using System.Windows.Controls;
using FireStudio.App.Connections;
using FireStudio.App.Features.DatabaseProperties;
using FireStudio.App.Tests.Support;
using FireStudio.App.Tests.Theming;
using FireStudio.App.Theming;
using FireStudio.Bridge;

namespace FireStudio.App.Tests.Features.DatabaseProperties;

// Builds the real properties document in each theme, with a secondary file, a description and an
// error line. Fails on binding errors; the images go to gallery/<theme>-properties.png for review.
public sealed class DatabasePropertiesViewTests
{
    [Theory]
    [MemberData(nameof(ControlGalleryTests.Themes), MemberType = typeof(ControlGalleryTests))]
    public void Properties_RendersWithoutBindingErrors(AppTheme theme) => Sta.Run(() =>
    {
        using var errors = new BindingErrors();
        var session = new FakeSession();
        session.Properties.Description = "Orders, customers and stock of the main warehouse";
        session.Properties.SecondaryFiles = [new SecondaryFileInfo { Name = @"C:\DATA\EMPLOYEE.FD2", StartPage = 50000 }];
        var properties = new DatabasePropertiesViewModel(new ActiveConnection(session, null), "employee.fdb");
        properties.LoadAsync().GetAwaiter().GetResult(); // The fake completes synchronously.
        session.PropertiesFailure = new CoreException("Error reading data from the connection.", CoreErrorKind.Connection);
        properties.LoadAsync().GetAwaiter().GetResult();

        var view = new DatabasePropertiesView { Width = 900, Height = 900 };
        var border = new Border { Child = view };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface.Panel");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "Font.UI");
        border.SetResourceReference(System.Windows.Documents.TextElement.FontSizeProperty, "FontSize.Body");
        border.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Brush.Text.Primary");
        ControlGalleryTests.ApplyTheme(border.Resources, theme);
        view.DataContext = properties;

        ControlGalleryTests.Save(border, $"{theme}-properties.png");

        Assert.Empty(errors.Messages);
    });
}
