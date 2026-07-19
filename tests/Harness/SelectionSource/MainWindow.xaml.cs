using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SelectionSource;

public partial class MainWindow : Window
{
    public const string SelectedText = "stable selected text";
    public const string SecondSelectedText = "alternate selected text";
    public const string ReadOnlySelectedText = "read-only selection";
    private readonly bool _noSelection;

    public MainWindow(bool noSelection)
    {
        _noSelection = noSelection;
        InitializeComponent();
        ContentRendered += SelectFixtureText;
    }

    private void SelectFixtureText(object? sender, EventArgs e)
    {
        if (_noSelection)
        {
            EditableSource.Focus();
            EditableSource.CaretIndex = EditableSource.Text.Length;
            EditableSource.Select(EditableSource.CaretIndex, 0);
            return;
        }

        SelectText(EditableSource, SelectedText);
    }

    private void SelectFirst(object sender, RoutedEventArgs e) =>
        SelectText(EditableSource, SelectedText);

    private void SelectSecond(object sender, RoutedEventArgs e) =>
        SelectText(SecondEditableSource, SecondSelectedText);

    private void ChangeFirstSelection(object sender, RoutedEventArgs e) =>
        SelectText(EditableSource, "Prefix");

    private void SelectReadOnly(object sender, RoutedEventArgs e) =>
        SelectText(ReadOnlySource, ReadOnlySelectedText);

    private static void SelectText(System.Windows.Controls.TextBox textBox, string text)
    {
        textBox.Focus();
        var start = textBox.Text.IndexOf(text, StringComparison.Ordinal);
        textBox.Select(start, text.Length);
    }

    private void SetMultiformatClipboard(object sender, RoutedEventArgs e)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, "fixed clipboard text", autoConvert: false);
        data.SetData(DataFormats.Text, "fixed clipboard text", autoConvert: false);
        data.SetData(DataFormats.Html, "<p>fixed clipboard text</p>", autoConvert: false);
        data.SetData(DataFormats.Rtf, @"{\rtf1 fixed clipboard text}", autoConvert: false);
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 1, 2, 3, 255 }, 4);
        bitmap.Freeze();
        data.SetData(DataFormats.Bitmap, bitmap, autoConvert: false);
        data.SetData(DataFormats.FileDrop, new StringCollection { @"C:\SelectionSourceFixture.txt" }, autoConvert: false);
        Clipboard.SetDataObject(data, copy: true);
    }
}
