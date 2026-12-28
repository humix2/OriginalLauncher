using System.IO;
using System.Text.Json;

namespace OriginalLauncher;

/// <summary>
/// 起動したエントリの使用回数・最終使用日時・frecency スコアを記録し、検索結果のランキングに使う。
/// %AppData%\OriginalLauncher\usage.json に永続化する。
/// </summary>
public sealed class UsageStore
{
    // スコアの半減期。1回の起動の重みはこの日数ごとに半分になる。
    // 単純な回数だと「昔たくさん使ったもの」が最近よく使うものより上に居座り続けるため、時間で減衰させる。
    private static readonly double HalfLifeDays = 7.0;

    private sealed class UsageEntry
    {
        public int Count { get; set; }
        public DateTime LastUsedUtc { get; set; }

        // LastUsedUtc 時点でのスコア。旧形式の usage.json には無いため null を許容し、読み込み時に Count から推定する。
        public double? Score { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _path;
    private readonly Dictionary<string, UsageEntry> _entries;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OriginalLauncher", "usage.json");

    public UsageStore(string path)
    {
        _path = path;
        _entries = Load(path);
    }

    private static Dictionary<string, UsageEntry> Load(string path)
    {
        if (File.Exists(path))
        {
            try
            {
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, UsageEntry>>(json, JsonOptions);
                if (loaded is not null)
                {
                    foreach (var entry in loaded.Values)
                    {
                        // 旧形式からの移行: 全起動が LastUsedUtc に行われたとみなす。
                        entry.Score ??= entry.Count;
                    }

                    return new Dictionary<string, UsageEntry>(loaded, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (JsonException)
            {
                // 壊れた usage.json は無視して空の状態から再開する。
            }
        }

        return new Dictionary<string, UsageEntry>(StringComparer.OrdinalIgnoreCase);
    }

    private static double Decay(double score, DateTime fromUtc, DateTime toUtc)
    {
        var days = Math.Max(0, (toUtc - fromUtc).TotalDays);
        return score * Math.Pow(0.5, days / HalfLifeDays);
    }

    /// <summary>
    /// エントリが起動されたことを記録する。
    /// </summary>
    public void RecordLaunch(string fullPath)
    {
        var now = DateTime.UtcNow;
        if (_entries.TryGetValue(fullPath, out var entry))
        {
            entry.Score = Decay(entry.Score ?? entry.Count, entry.LastUsedUtc, now) + 1;
            entry.Count++;
            entry.LastUsedUtc = now;
        }
        else
        {
            _entries[fullPath] = new UsageEntry { Count = 1, LastUsedUtc = now, Score = 1 };
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(_entries, JsonOptions));
    }

    public int GetCount(string fullPath) =>
        _entries.TryGetValue(fullPath, out var entry) ? entry.Count : 0;

    /// <summary>
    /// 使用頻度と新しさを合わせたスコア（frecency）。起動ごとに +1 され、半減期 <see cref="HalfLifeDays"/> 日で減衰する。
    /// 並べ替えで比較する場合は全エントリで同じ <paramref name="nowUtc"/> を渡すこと。呼び出しごとに現在時刻を
    /// 取ると、同じキーを共有するエントリ（Steam ゲームとそのインストール先フォルダ等）でも評価順によって
    /// わずかにスコアがずれ、同点時の種別優先順位が効かなくなる。
    /// </summary>
    public double GetScore(string fullPath, DateTime nowUtc) =>
        _entries.TryGetValue(fullPath, out var entry)
            ? Decay(entry.Score ?? entry.Count, entry.LastUsedUtc, nowUtc)
            : 0;

    public DateTime GetLastUsedUtc(string fullPath) =>
        _entries.TryGetValue(fullPath, out var entry) ? entry.LastUsedUtc : DateTime.MinValue;
}
