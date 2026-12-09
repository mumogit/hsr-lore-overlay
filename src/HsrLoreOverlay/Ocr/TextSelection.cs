using System.Text;

namespace HsrLoreOverlay.Ocr;

/// <summary>
/// 静止画をドラッグで囲んだ所の文字を、OCR の単語から集める（用語の追加の申請の入口）。
/// 画像は使わず、OCR が読んだ文字だけを使う。
/// </summary>
internal static class TextSelection
{
    /// <summary>
    /// 中心が rect（元画像の座標）に入る単語を、行ごとに上から並べてつなぐ。
    /// 前処理ごとに読んだ結果のうち、囲んだ所の文字（空白と記号を除く）がいちばん多いものを使う。どれにもなければ空。
    /// </summary>
    public static string Collect(IReadOnlyList<IReadOnlyList<OcrLine>> variants, Rectangle rect)
    {
        var best = "";
        var bestLength = 0;
        foreach (var lines in variants)
        {
            var text = CollectFrom(lines, rect);
            var length = TextNormalizer.ForMatching(text, loose: false).Length;
            if (length > bestLength)
            {
                best = text;
                bestLength = length;
            }
        }
        return best;
    }

    private static string CollectFrom(IReadOnlyList<OcrLine> lines, Rectangle rect)
    {
        var picked = lines
            .Select(line => line.Words.Where(w => rect.Contains(Center(w.Box))).ToList())
            .Where(words => words.Count > 0)
            .OrderBy(words => words.Min(w => w.Box.Top))
            .ThenBy(words => words.Min(w => w.Box.Left));

        // 日本語は単語（多くは1文字）を詰めてつなぐ。英数字の単語どうしのあいだだけ空白を入れる
        var sb = new StringBuilder();
        foreach (var words in picked)
        {
            foreach (var word in words)
            {
                var text = word.Text.Trim();
                if (text.Length == 0) continue;
                if (sb.Length > 0 && IsAsciiWordChar(sb[^1]) && IsAsciiWordChar(text[0])) sb.Append(' ');
                sb.Append(text);
            }
        }
        return sb.ToString();
    }

    private static Point Center(Rectangle r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    private static bool IsAsciiWordChar(char c) => char.IsAsciiLetterOrDigit(c);
}
