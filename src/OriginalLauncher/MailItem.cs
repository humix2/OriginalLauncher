namespace OriginalLauncher;

/// <summary>
/// "/i" で表示する受信トレイ一覧の1行。
/// </summary>
public sealed class MailItem(uint uid, string sender, string subject, DateTimeOffset receivedAt, bool isUnread, ulong? threadId)
{
    public uint Uid { get; } = uid;
    public string Sender { get; } = sender;
    public string Subject { get; } = subject;
    public bool IsUnread { get; } = isUnread;

    // Gmail の Web 版は、スレッド ID を16進表記にしたものを URL に使う。
    public ulong? ThreadId { get; } = threadId;

    public MailItem AsRead() => new(Uid, Sender, Subject, receivedAt, false, ThreadId);

    public string ReceivedText
    {
        get
        {
            var local = receivedAt.LocalDateTime;
            var today = DateTime.Today;
            return local.Date == today ? local.ToString("HH:mm")
                : local.Year == today.Year ? local.ToString("M/d")
                : local.ToString("yyyy/M/d");
        }
    }
}
