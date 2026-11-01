using System.IO;

namespace OriginalLauncher;

public enum IndexedEntryKind
{
    Folder,
    Executable,
    Shortcut,
    SteamGame,
    StoreApp,
    Bookmark,
}

public sealed record IndexedEntry(string DisplayName, string FullPath, IndexedEntryKind Kind)
{
    // SteamGame のみ使用。appmanifest から読んだ appid（"steam://rungameid/<appid>" の起動に必要）。
    public string? SteamAppId { get; init; }

    // StoreApp のみ使用。パッケージの AppUserModelId（"shell:AppsFolder\<AUMID>" の起動に必要）。
    public string? AppUserModelId { get; init; }

    // SteamGame / StoreApp で使用。それぞれ Steam ライブラリキャッシュ・AppxManifest から見つけた
    // アイコン画像への実パス。見つからなければ null（IconProvider が FullPath へのフォールバックを試みる）。
    public string? IconOverridePath { get; init; }

    public string Tag => Kind switch
    {
        IndexedEntryKind.Folder => "DIR",
        IndexedEntryKind.Executable => "EXE",
        IndexedEntryKind.Shortcut => "LNK",
        IndexedEntryKind.SteamGame => "STEAM",
        IndexedEntryKind.StoreApp => "APP",
        IndexedEntryKind.Bookmark => "BMK",
        _ => "",
    };

    // SteamGame / StoreApp は FullPath を「インストール先フォルダ」（フォルダを開く機能・使用回数記録の
    // キーに使う実パス）に使うため、実際の起動には別途 URI/シェル名前空間パスが必要。
    // それ以外の種別は FullPath がそのまま起動対象。
    public string LaunchTarget => Kind switch
    {
        IndexedEntryKind.SteamGame when SteamAppId is not null => $"steam://rungameid/{SteamAppId}",
        IndexedEntryKind.StoreApp when AppUserModelId is not null => $"shell:AppsFolder\\{AppUserModelId}",
        _ => FullPath,
    };
}

/// <summary>
/// 設定済みルートを走査し、フォルダ・拡張子ホワイトリストに合致するファイルのみを収集する。
/// 既定除外名・ルート別除外パス・走査深度制限で VS 等が作る深いノイズフォルダを弾く。
/// </summary>
public sealed class FileIndexer(LauncherConfig config)
{
    public IReadOnlyList<IndexedEntry> BuildIndex()
    {
        var entries = new List<IndexedEntry>();
        foreach (var root in config.Roots)
        {
            if (Directory.Exists(root.Path))
            {
                Walk(root.Path, root, depth: 0, entries);
            }
        }

        return entries;
    }

    private void Walk(string directory, RootConfig root, int depth, List<IndexedEntry> entries)
    {
        if (depth > root.MaxDepth)
        {
            return;
        }

        IEnumerable<string> children;
        try
        {
            children = Directory.EnumerateFileSystemEntries(directory);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return;
        }

        foreach (var childPath in children)
        {
            var name = Path.GetFileName(childPath);
            if (IsExcluded(childPath, name, root))
            {
                continue;
            }

            if (Directory.Exists(childPath))
            {
                entries.Add(new IndexedEntry(name, childPath, IndexedEntryKind.Folder));
                Walk(childPath, root, depth + 1, entries);
                continue;
            }

            var extension = Path.GetExtension(childPath);
            if (!config.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var kind = extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                ? IndexedEntryKind.Shortcut
                : IndexedEntryKind.Executable;
            entries.Add(new IndexedEntry(Path.GetFileNameWithoutExtension(childPath), childPath, kind));
        }
    }

    /// <summary>
    /// 設定のブックマークを検索対象のエントリにする。走査はせず、存在するパスだけを 1 件ずつ登録する。
    /// </summary>
    public static IReadOnlyList<IndexedEntry> BuildBookmarks(LauncherConfig config)
    {
        var entries = new List<IndexedEntry>();
        foreach (var bookmark in config.Bookmarks)
        {
            var path = bookmark.Path.Trim();
            if (path.Length > 0 && (Directory.Exists(path) || File.Exists(path)))
            {
                entries.Add(new IndexedEntry(bookmark.EffectiveName, path, IndexedEntryKind.Bookmark));
            }
        }

        return entries;
    }

    private bool IsExcluded(string fullPath, string name, RootConfig root)
    {
        if (config.ExcludeNames.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var excluded in root.Excludes)
        {
            if (fullPath.StartsWith(excluded, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
