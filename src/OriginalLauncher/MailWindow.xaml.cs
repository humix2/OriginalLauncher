using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace OriginalLauncher;

/// <summary>
/// メール本文を簡易表示するポップアップ。装飾や画像は再現せず、必要ならブラウザの Gmail で開く。
/// </summary>
public partial class MailWindow : Window
{
    private static readonly SolidColorBrush LinkBrush = new(System.Windows.Media.Color.FromRgb(0x7f, 0xb2, 0xe5));

    private readonly MailItem _mail;
    private readonly GmailService _gmail;
    private readonly Action _backToList;
    private readonly CancellationTokenSource _closed = new();

    public MailWindow(MailItem mail, GmailService gmail, string fontFamily, Action backToList)
    {
        InitializeComponent();
        _mail = mail;
        _gmail = gmail;
        _backToList = backToList;

        FontFamily = new System.Windows.Media.FontFamily(fontFamily);
        SubjectText.Text = mail.Subject;
        SenderText.Text = mail.SenderWithAddress;
        DateText.Text = mail.ReceivedFullText;
        ShowMessage("読み込み中…");
        Loaded += async (_, _) => await LoadBodyAsync();
        Closed += (_, _) => _closed.Cancel();
    }

    private async Task LoadBodyAsync()
    {
        MailBody body;
        try
        {
            body = await _gmail.FetchBodyAsync(_mail, _closed.Token);
        }
        catch (Exception ex)
        {
            if (!_closed.IsCancellationRequested)
            {
                ShowMessage($"本文を取得できませんでした: {GmailService.DescribeError(ex)}");
            }

            return;
        }

        if (_closed.IsCancellationRequested)
        {
            return;
        }

        ShowBody(body);
        _gmail.MarkAsRead(_mail);
    }

    private void ShowBody(MailBody body)
    {
        if (body.AttachmentNames.Count > 0)
        {
            AttachmentText.Text = $"添付: {string.Join(", ", body.AttachmentNames)}";
            AttachmentText.Visibility = Visibility.Visible;
        }

        if (body.IsEmpty)
        {
            ShowMessage("表示できる文字がありません（画像だけのメールなど）。Ctrl+Enter でブラウザから確認できます。");
            return;
        }

        var document = CreateDocument();
        var paragraph = AddParagraph(document);
        foreach (var run in body.Runs)
        {
            var lines = run.Text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                {
                    paragraph = AddParagraph(document);
                }

                if (lines[i].Length > 0)
                {
                    paragraph.Inlines.Add(run.Url is null ? new Run(lines[i]) : CreateLink(lines[i], run.Url));
                }
            }
        }

        BodyViewer.Document = document;
        BodyViewer.Focus();
    }

    private void ShowMessage(string message)
    {
        var document = CreateDocument();
        AddParagraph(document).Inlines.Add(new Run(message));
        BodyViewer.Document = document;
    }

    private FlowDocument CreateDocument() => new()
    {
        FontFamily = FontFamily,
        FontSize = 13.5,
        LineHeight = 21,
        Foreground = BodyViewer.Foreground,
        PagePadding = new Thickness(20, 14, 20, 14),
        TextAlignment = TextAlignment.Left,
    };

    private static Paragraph AddParagraph(FlowDocument document)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        document.Blocks.Add(paragraph);
        return paragraph;
    }

    private static Hyperlink CreateLink(string text, string url)
    {
        // 表示文字と実際の行き先が違うリンクに気づけるよう、マウスを乗せると URL を表示する。
        var link = new Hyperlink(new Run(text)) { Foreground = LinkBrush, ToolTip = url };
        link.Click += (_, _) => OpenUrl(url);
        return link;
    }

    private static bool OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    private void OpenInBrowser()
    {
        if (OpenUrl(_gmail.BuildWebUrl(_mail)))
        {
            _gmail.MarkAsRead(_mail);
            Close();
        }
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            _backToList();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            OpenInBrowser();
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();

    private void OpenInBrowserButton_Click(object sender, RoutedEventArgs e) => OpenInBrowser();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
