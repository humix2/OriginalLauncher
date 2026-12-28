using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;

namespace OriginalLauncher;

/// <summary>
/// Gmail の受信トレイのうち「メイン」に入る最新メールを IMAP で取得し、メモリに保持する。
/// 本文は開いたときに1通ずつ取得し、添付ファイルは取得しない。既読にするのは一覧から開いたメールだけで、一覧の取得では既読状態を変えない。
/// 状態の読み書きは UI スレッドから行う前提（通信だけを別スレッドで実行する）。
/// </summary>
public sealed class GmailService(LauncherConfig config)
{
    private const int MessageCount = 20;
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(1);

    private Task? _inFlight;
    private int _generation;

    // 開いたがまだ Gmail 側へ既読を反映できていないメール。通信に失敗しても次回の取得時に再送する。
    private readonly HashSet<uint> _pendingReads = [];

    public bool IsConfigured => !string.IsNullOrWhiteSpace(config.GmailAddress);
    public IReadOnlyList<MailItem> Messages { get; private set; } = [];
    public DateTime? UpdatedAt { get; private set; }

    /// <summary>直近の取得が失敗した場合の説明。成功すると null に戻る。</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// 最新の一覧を取得する。取得中に再度呼ばれた場合は同じ取得を共有する。失敗は例外ではなく Error に入る。
    /// </summary>
    public Task RefreshAsync()
    {
        if (!IsConfigured)
        {
            return Task.CompletedTask;
        }

        if (_inFlight is null || _inFlight.IsCompleted)
        {
            _inFlight = RefreshCoreAsync();
        }

        return _inFlight;
    }

    /// <summary>
    /// 前回の取得から時間が経っている場合だけ取得する（ポップアップを開くたびの接続を避ける）。
    /// </summary>
    public Task RefreshIfStaleAsync() =>
        UpdatedAt is { } updatedAt && DateTime.Now - updatedAt < StaleAfter ? Task.CompletedTask : RefreshAsync();

    /// <summary>アカウント設定の変更後に呼ぶ。取得中の古い結果も破棄する。</summary>
    public void Reset()
    {
        _generation++;
        _inFlight = null;
        _pendingReads.Clear();
        Messages = [];
        UpdatedAt = null;
        Error = null;
    }

    /// <summary>一覧から開いたメールを既読にする。手元の一覧にはすぐ反映し、Gmail へは裏で反映する。</summary>
    public void MarkAsRead(MailItem item)
    {
        if (!item.IsUnread)
        {
            return;
        }

        _pendingReads.Add(item.Uid);
        Messages = ApplyPendingReads(Messages);
        _ = RefreshAsync();
    }

    private IReadOnlyList<MailItem> ApplyPendingReads(IReadOnlyList<MailItem> messages) =>
        messages.Select(message => _pendingReads.Contains(message.Uid) ? message.AsRead() : message).ToList();

    public string BuildWebUrl(MailItem item)
    {
        // ブラウザで複数アカウントにログインしていても正しい方が開くよう authuser を付ける。
        var url = $"https://mail.google.com/mail/?authuser={Uri.EscapeDataString(config.GmailAddress)}#inbox";
        return item.ThreadId is { } threadId ? $"{url}/{threadId:x}" : url;
    }

    private async Task RefreshCoreAsync()
    {
        // 取得中に別のメールが開かれた場合は、その既読を反映するためにもう一度行う。
        while (await FetchOnceAsync() && _pendingReads.Count > 0)
        {
        }
    }

    private async Task<bool> FetchOnceAsync()
    {
        var generation = _generation;
        var address = config.GmailAddress;
        var readUids = _pendingReads.ToArray();
        IReadOnlyList<MailItem>? messages = null;
        string? error = null;
        try
        {
            messages = await Task.Run(() =>
            {
                return FetchLatestAsync(address, ReadPassword(address), readUids);
            });
        }
        catch (Exception ex)
        {
            error = DescribeError(ex);
        }

        if (generation != _generation)
        {
            return false;
        }

        Error = error;
        if (messages is not null)
        {
            _pendingReads.ExceptWith(readUids);
            Messages = ApplyPendingReads(messages);
            UpdatedAt = DateTime.Now;
        }

        return messages is not null;
    }

    /// <summary>
    /// 「メイン」の最新メールを新しい順に返す。readUids があれば先に既読にする。設定画面の接続テストからも使う。
    /// </summary>
    public static async Task<IReadOnlyList<MailItem>> FetchLatestAsync(string address, string password, params uint[] readUids)
    {
        using var cancellation = new CancellationTokenSource(FetchTimeout);
        using var client = await ConnectAsync(address, password, cancellation.Token);
        var messages = await ReadLatestAsync(client, readUids, cancellation.Token);
        await client.DisconnectAsync(true, cancellation.Token);
        return messages;
    }

    /// <summary>メール1通の本文を取得する。既読にはしない（表示できてから MarkAsRead を呼ぶ）。</summary>
    public Task<MailBody> FetchBodyAsync(MailItem item, CancellationToken cancellationToken)
    {
        var address = config.GmailAddress;
        return Task.Run(async () =>
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cancellation.CancelAfter(FetchTimeout);
            using var client = await ConnectAsync(address, ReadPassword(address), cancellation.Token);
            var body = await ReadBodyAsync(client, item.Uid, cancellation.Token);
            await client.DisconnectAsync(true, cancellation.Token);
            return body;
        }, cancellationToken);
    }

    private static string ReadPassword(string address) =>
        CredentialStore.ReadGmailPassword(address)
            ?? throw new InvalidOperationException("アプリ パスワードが未設定です（/o で設定）");

    private static async Task<ImapClient> ConnectAsync(string address, string password, CancellationToken cancellationToken)
    {
        var client = new ImapClient();
        try
        {
            await client.ConnectAsync("imap.gmail.com", 993, SecureSocketOptions.SslOnConnect, cancellationToken);
            await client.AuthenticateAsync(address, password, cancellationToken);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<MailBody> ReadBodyAsync(ImapClient client, uint uid, CancellationToken cancellationToken)
    {
        var inbox = client.Inbox!;
        await inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken);

        // 添付ファイルまでダウンロードしないよう、先に構造だけを調べて本文のパートだけを取得する。
        var id = new UniqueId(uid);
        var summaries = await inbox.FetchAsync([id], MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure, cancellationToken);
        var summary = summaries.FirstOrDefault()
            ?? throw new InvalidOperationException("メールが見つかりません（削除または移動された可能性があります）");
        var attachments = summary.Attachments.Select(part => part.FileName ?? "(名前なし)").ToList();

        // テキスト版は「HTML 非対応の方へ」という案内だけのことがあるため、HTML 版から取り出した文字を優先する。
        // HTML 版が画像だけで文字を取り出せない場合は、テキスト版を使う。
        foreach (var part in new[] { summary.HtmlBody, summary.TextBody })
        {
            if (part is null || await inbox.GetBodyPartAsync(id, part, cancellationToken) is not TextPart text)
            {
                continue;
            }

            var body = text.IsHtml ? MailBody.FromHtml(text.Text, attachments) : MailBody.FromPlainText(text.Text, attachments);
            if (!body.IsEmpty)
            {
                return body;
            }
        }

        return MailBody.FromPlainText("", attachments);
    }

    private static async Task<IReadOnlyList<MailItem>> ReadLatestAsync(ImapClient client, uint[] readUids, CancellationToken cancellationToken)
    {
        var inbox = client.Inbox!;
        await inbox.OpenAsync(readUids.Length > 0 ? FolderAccess.ReadWrite : FolderAccess.ReadOnly, cancellationToken);
        if (readUids.Length > 0)
        {
            var uids = readUids.Select(uid => new UniqueId(uid)).ToList();
            await inbox.AddFlagsAsync(uids, MessageFlags.Seen, true, cancellationToken);
        }

        // プロモーション・ソーシャル等のタブに入るメールを除くため、Gmail の検索構文で「メイン」だけに絞る。
        // 一覧を20件に切ってから除くと件数が減ってしまうため、先に検索してから最新分を取り出す。
        var matches = await inbox.SearchAsync(SearchQuery.GMailRawSearch("category:primary"), cancellationToken);
        var latest = matches.OrderByDescending(uid => uid.Id).Take(MessageCount).ToList();
        if (latest.Count == 0)
        {
            return [];
        }

        var items = MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope
            | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.GMailThreadId;

        var summaries = await inbox.FetchAsync(latest, items, cancellationToken);
        return summaries.OrderByDescending(summary => summary.UniqueId.Id).Select(ToMailItem).ToList();
    }

    private static MailItem ToMailItem(IMessageSummary summary)
    {
        var from = summary.Envelope?.From?.Mailboxes.FirstOrDefault();
        var sender = string.IsNullOrWhiteSpace(from?.Name) ? from?.Address : from.Name;
        var subject = summary.Envelope?.Subject;
        return new MailItem(
            summary.UniqueId.Id,
            string.IsNullOrWhiteSpace(sender) ? "(差出人不明)" : sender,
            from?.Address ?? "",
            string.IsNullOrWhiteSpace(subject) ? "(件名なし)" : subject.ReplaceLineEndings(" "),
            summary.InternalDate ?? summary.Date,
            !(summary.Flags ?? MessageFlags.None).HasFlag(MessageFlags.Seen),
            summary.GMailThreadId);
    }

    public static string DescribeError(Exception ex) => ex switch
    {
        AuthenticationException => "認証に失敗しました（アドレスとアプリ パスワードを確認してください）",
        OperationCanceledException or TimeoutException => "接続がタイムアウトしました",
        System.Net.Sockets.SocketException => "Gmail に接続できません（ネットワークを確認してください）",
        _ => ex.Message.ReplaceLineEndings(" "),
    };
}
