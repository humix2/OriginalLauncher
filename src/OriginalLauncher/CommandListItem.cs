using System.Windows.Media;

namespace OriginalLauncher;

/// <summary>
/// "/" で始まる入力中に候補欄へ出す機能一覧（コマンド・検索ショートカット）の1行。
/// ResultItem と同じ DataTemplate で表示できるよう、DisplayName / Tag / Icon を揃えている。
/// </summary>
public sealed class CommandListItem(string prefix, string description, string tag, Action execute)
{
    public string DisplayName { get; } = $"{prefix}　{description}";
    public string Tag { get; } = tag;
    public ImageSource? Icon => null;
    public Action Execute { get; } = execute;
}
