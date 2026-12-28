using System.Windows;
using System.Windows.Controls;

namespace OriginalLauncher;

/// <summary>
/// 候補欄の行テンプレートを、メールとそれ以外（検索結果・機能一覧）で切り替える。
/// </summary>
public sealed class ResultTemplateSelector : DataTemplateSelector
{
    public DataTemplate? EntryTemplate { get; set; }
    public DataTemplate? MailTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is MailItem ? MailTemplate : EntryTemplate;
}
