using System.IO;
using System.Text.Json;

namespace OriginalLauncher;

/// <summary>
/// インデックス対象ルート・除外パターン・拡張子ホワイトリストの設定。
/// %AppData%\OriginalLauncher\config.json に保存し、なければ既定値で新規作成する。
/// </summary>
public sealed class LauncherConfig
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public List<RootConfig> Roots { get; set; } = [];

    // VS 等が作る深いノイズフォルダを既定で除外する（設計メモの検討事項）。
    public List<string> ExcludeNames { get; set; } =
    [
        "node_modules", "obj", "bin", "packages", ".git", ".vs", ".idea", "bower_components", "dist", "$RECYCLE.BIN",
    ];

    // フォルダは常に対象。ファイルはここに列挙した拡張子のみを表示対象にする。
    public List<string> Extensions { get; set; } = [".exe", ".lnk"];

    // ポップアップの起動キー。既定は CapsLock（修飾キーなし）。
    public HotkeyConfig Hotkey { get; set; } = new();

    // true の場合、フルスクリーンで実行中のアプリ（ゲームなど）がフォアグラウンドのとき
    // 起動キーを無視する（キー入力はそのままアプリに渡る）。
    public bool SuppressHotkeyWhenFullscreen { get; set; } = false;

    // 検索結果の最大表示件数。
    public int MaxResults { get; set; } = 20;

    // 検索結果一覧（表示名・種別タグ）のフォント。既定は BIZ UDPゴシック（Windows 10 1809+ 標準搭載）。
    // インストールされていないフォント名を指定した場合は WPF のフォントフォールバックに任せる。
    public string ResultFontFamily { get; set; } = "BIZ UDPゴシック";

    // "/m" → GoogleMap 検索、"/a" → Amazon 検索のような、プレフィックス+検索語をURLに載せて
    // ブラウザで開くショートカット。fenrir 時代の運用を踏襲する。
    public List<SearchShortcutConfig> SearchShortcuts { get; set; } =
    [
        new SearchShortcutConfig
        {
            Prefix = "//",
            UrlTemplate = "https://www.google.com/search?q={query}",
            Description = "ブラウザ検索 (Google)",
        },
    ];

    // インデックス対象ルートの外にある特定のフォルダ/ファイルを個別に検索対象へ加えるブックマーク。
    // 走査せずにそのまま 1 件として登録されるため、深い階層や除外設定にかかる場所も直接呼び出せる。
    public List<BookmarkConfig> Bookmarks { get; set; } = [];

    // "/i" で受信トレイを表示する Gmail アドレス。空なら無効。
    // アプリ パスワードはここには保存せず、CredentialStore（Windows 資格情報マネージャー）に置く。
    public string GmailAddress { get; set; } = "";

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OriginalLauncher", "config.json");

    public static LauncherConfig LoadOrCreateDefault(string path)
    {
        if (File.Exists(path))
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<LauncherConfig>(json, JsonOptions) ?? CreateDefault();
        }

        var config = CreateDefault();
        config.Save(path);
        return config;
    }

    private static LauncherConfig CreateDefault()
    {
        // 既定はデスクトップとスタートメニュー（exe/lnk が自然に集まる場所）のみ。
        // ドライブ全体などを索引したい場合は config.json に手動で root を追加する。
        return new LauncherConfig
        {
            Roots =
            [
                new RootConfig { Path = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), MaxDepth = 3 },
                new RootConfig { Path = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), MaxDepth = 5 },
                new RootConfig { Path = Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), MaxDepth = 5 },
            ],
        };
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }
}

public sealed class RootConfig
{
    public string Path { get; set; } = "";
    public int MaxDepth { get; set; } = 4;

    // fenrir の "-" 除外指定に相当。この配下に前方一致するパスは走査しない。
    public List<string> Excludes { get; set; } = [];
}

public sealed class BookmarkConfig
{
    // 検索に使う表示名。空ならパスのフォルダ名/ファイル名（拡張子なし）を使う。
    public string Name { get; set; } = "";

    // ブックマークするフォルダまたはファイルのフルパス。
    public string Path { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Name))
            {
                return Name.Trim();
            }

            var trimmed = Path.Trim().TrimEnd('\\', '/');
            var name = File.Exists(trimmed)
                ? System.IO.Path.GetFileNameWithoutExtension(trimmed)
                : System.IO.Path.GetFileName(trimmed);

            // "D:\" のようなドライブルートはファイル名部分が空になるため、パスそのものを表示名にする。
            return string.IsNullOrEmpty(name) ? Path.Trim() : name;
        }
    }
}

public sealed class HotkeyConfig
{
    // "CapsLock" のほか、System.Windows.Input.Key の名前（例: "Space", "F13", "OemTilde"）を指定できる。
    public string Key { get; set; } = "CapsLock";

    // "Alt" / "Control" / "Shift" / "Windows" を組み合わせて指定する。既定は修飾キーなし。
    public List<string> Modifiers { get; set; } = [];
}

public sealed class SearchShortcutConfig
{
    // クエリ先頭に付けるプレフィックス（例: "/m", "/a", "//"）。プレフィックスちょうどを入力すると
    // 入力欄がクリアされ、続く文字列が検索語として {query} に埋め込まれる。
    public string Prefix { get; set; } = "";

    // {query} をエンコード済みの検索語で置き換えて開く URL。
    public string UrlTemplate { get; set; } = "";

    // 何のショートカットかを表す短い説明。プレフィックス入力後、入力欄の右側に表示される
    // （今どの機能を使っているかを意識させるため）。
    public string Description { get; set; } = "";

    private const string QueryPlaceholder = "{query}";

    public string GetSearchUrl(string query) => UrlTemplate.Replace(QueryPlaceholder, Uri.EscapeDataString(query));

    /// <summary>
    /// 検索語なしで実行したときに開く URL。通常は UrlTemplate のサイトのトップページ。
    /// "https://www.google.com/maps/search/{query}" のように検索語がパスに入る場合は、ドメイン直下だと
    /// 別のサービス（Google 検索）になってしまうため、検索語の手前までの URL を使う。
    /// </summary>
    public string GetTopPageUrl()
    {
        var emptySearchUrl = GetSearchUrl("");
        if (!Uri.TryCreate(emptySearchUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return emptySearchUrl;
        }

        var queryIndex = UrlTemplate.IndexOf(QueryPlaceholder, StringComparison.Ordinal);
        var pathEnd = UrlTemplate.IndexOfAny(['?', '#']);
        var isInPath = queryIndex >= 0 && (pathEnd < 0 || queryIndex < pathEnd);
        return isInPath ? UrlTemplate[..queryIndex] : uri.GetLeftPart(UriPartial.Authority) + "/";
    }
}
