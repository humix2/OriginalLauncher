using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using MimeKit.Text;

namespace OriginalLauncher;

/// <summary>本文の一区切り。Url があればリンクとして表示する。</summary>
public sealed record MailTextRun(string Text, string? Url);

/// <summary>
/// メール本文を装飾なしのテキスト（＋リンク）にしたもの。
/// HTML メールも文字だけを取り出し、画像の読み込みやスクリプトの実行は一切行わない
/// （開封確認用の画像で送信者に開封を知られることもない）。
/// </summary>
public sealed partial class MailBody
{
    public IReadOnlyList<MailTextRun> Runs { get; }
    public IReadOnlyList<string> AttachmentNames { get; }
    public bool IsEmpty => Runs.All(run => string.IsNullOrWhiteSpace(run.Text));

    private MailBody(IReadOnlyList<MailTextRun> runs, IReadOnlyList<string> attachmentNames)
    {
        Runs = runs;
        AttachmentNames = attachmentNames;
    }

    public static MailBody FromPlainText(string text, IReadOnlyList<string> attachmentNames)
    {
        var runs = new List<MailTextRun>();
        AddLinkified(runs, text.ReplaceLineEndings("\n").Trim('\n'));
        return new MailBody(runs, attachmentNames);
    }

    public static MailBody FromHtml(string html, IReadOnlyList<string> attachmentNames)
    {
        var builder = new HtmlTextBuilder();
        var tokenizer = new HtmlTokenizer(new StringReader(html));
        string? skipUntil = null;
        while (tokenizer.ReadNextToken(out var token))
        {
            if (token is HtmlTagToken tag)
            {
                var name = tag.Name.ToLowerInvariant();
                if (skipUntil is not null)
                {
                    if (tag.IsEndTag && name == skipUntil)
                    {
                        skipUntil = null;
                    }
                }
                else if (!tag.IsEndTag && !tag.IsEmptyElement && name is ("style" or "script" or "title"))
                {
                    skipUntil = name;
                }
                else
                {
                    builder.HandleTag(name, tag);
                }
            }
            else if (skipUntil is null && token.Kind == HtmlTokenKind.Data && token is HtmlDataToken data)
            {
                builder.AppendText(data.Data);
            }
        }

        var runs = new List<MailTextRun>();
        foreach (var (text, url) in builder.Segments)
        {
            if (url is null)
            {
                AddLinkified(runs, text);
            }
            else
            {
                runs.Add(new MailTextRun(text, url));
            }
        }

        return new MailBody(runs, attachmentNames);
    }

    // 日本語の文章に続けて書かれた URL でも正しく切れるよう、URL に使える ASCII 文字だけを対象にする。
    [GeneratedRegex("""https?://[!#-;=?-~]+""", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    private static void AddLinkified(List<MailTextRun> runs, string text)
    {
        var position = 0;
        foreach (Match match in UrlPattern().Matches(text))
        {
            // 文末の句読点や、URL を囲む閉じ括弧は URL に含めない。
            var url = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', '\'', ']', '}');
            if (!url.Contains('('))
            {
                url = url.TrimEnd(')');
            }

            if (!IsWebUrl(url))
            {
                continue;
            }

            if (match.Index > position)
            {
                runs.Add(new MailTextRun(text[position..match.Index], null));
            }

            runs.Add(new MailTextRun(url, url));
            position = match.Index + url.Length;
        }

        if (position < text.Length)
        {
            runs.Add(new MailTextRun(text[position..], null));
        }
    }

    // 既定のアプリに渡して開くため、Web 以外（file: や独自プロトコル等）はリンクにしない。
    private static bool IsWebUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// HTML の文字だけを、空白の畳み込みとブロック要素の改行を反映しながら組み立てる。
    /// </summary>
    private sealed class HtmlTextBuilder
    {
        private readonly List<(StringBuilder Text, string? Url)> _segments = [];
        private string? _url;
        private int _pendingNewlines;
        private bool _pendingSpace;
        private int _preDepth;

        public IEnumerable<(string Text, string? Url)> Segments => _segments.Select(s => (s.Text.ToString(), s.Url));

        public void HandleTag(string name, HtmlTagToken tag)
        {
            switch (name)
            {
                case "br" when !tag.IsEndTag:
                    _pendingNewlines++;
                    break;
                case "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "ul" or "ol" or "blockquote" or "hr":
                    _pendingNewlines = Math.Max(_pendingNewlines, 2);
                    break;
                case "div" or "tr" or "table" or "section" or "article" or "header" or "footer":
                    _pendingNewlines = Math.Max(_pendingNewlines, 1);
                    break;
                case "td" or "th":
                    _pendingSpace = true;
                    break;
                case "li":
                    _pendingNewlines = Math.Max(_pendingNewlines, 1);
                    if (!tag.IsEndTag)
                    {
                        AppendText("・");
                    }

                    break;
                case "pre":
                    _pendingNewlines = Math.Max(_pendingNewlines, 1);
                    _preDepth = Math.Max(0, _preDepth + (tag.IsEndTag ? -1 : 1));
                    break;
                case "a":
                    var href = tag.IsEndTag ? null : GetAttribute(tag, "href")?.Trim();
                    _url = IsWebUrl(href) ? href : null;
                    break;
                case "img" when _url is not null:
                    // 画像だけのリンク（ボタン画像等）は、代替テキストが無いと行き先ごと消えてしまう。
                    AppendText(GetAttribute(tag, "alt") ?? "");
                    break;
            }
        }

        public void AppendText(string text)
        {
            foreach (var ch in text)
            {
                if (_preDepth > 0 && ch == '\n')
                {
                    _pendingNewlines++;
                }
                else if (_preDepth > 0 && ch is (' ' or '\t'))
                {
                    Append(ch);
                }
                else if (char.IsWhiteSpace(ch) && ch != '\u3000')
                {
                    _pendingSpace = true;
                }
                else if (ch is not ('\u200B' or '\u200C' or '\u034F' or '\u00AD' or '\uFEFF'))
                {
                    // 上の除外は、一覧のプレビュー文を調整するために詰め込まれる見えない文字。
                    Append(ch);
                }
            }
        }

        private void Append(char ch)
        {
            if (_segments.Count > 0)
            {
                if (_pendingNewlines > 0)
                {
                    Write(new string('\n', Math.Min(_pendingNewlines, 2)), null);
                }
                else if (_pendingSpace)
                {
                    Write(" ", _segments[^1].Url == _url ? _url : null);
                }
            }

            _pendingNewlines = 0;
            _pendingSpace = false;
            Write(ch.ToString(), _url);
        }

        private void Write(string text, string? url)
        {
            if (_segments.Count == 0 || _segments[^1].Url != url)
            {
                _segments.Add((new StringBuilder(), url));
            }

            _segments[^1].Text.Append(text);
        }

        private static string? GetAttribute(HtmlTagToken tag, string name) =>
            tag.Attributes.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;
    }
}
