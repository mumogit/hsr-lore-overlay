using System.Text;

namespace HsrLoreOverlay.Ocr;

/// <summary>
/// 照合用の正規化。用語とOCR結果の両方に同じ処理をかけ、OCRの揺れを吸収する（OCR の方式を比べた検証で決めた）。
/// アプリのほか、OCR の方式を比べる検証の道具も、このファイルをリンクで取り込んでそのまま使う。
/// </summary>
internal static class TextNormalizer
{
    /// <summary>
    /// ゆるい照合を使う表記の長さの下限（strict の正規化のあとの文字数）。
    /// 短い表記にゆるい照合を使うと誤検出が増える（例: 「シペ」が「デシベル」の一部に一致する）。
    /// </summary>
    public const int MinLooseLength = 3;

    // Windows OCR は長音「ー」や漢数字「一」をハイフンとして返すことがある（例: ヤリーロ → ヤリ-ロ）
    private const string DashLike = "-‐‑‒–—―−─ー一";

    // 照合では無視する記号。OCRが紛れ込ませたり落としたりしやすい（例: 星核ハンター → 星核ハ,ンター）。
    // かぎ括弧「」『』と丸括弧は用語の一部（例: 「開拓」）なので残す
    private const string Ignorable = ",、.。・･:;!?'\"`~〜…‥_|/\\";

    // OCRが取り違えやすい漢字とカタカナの組（例: ピノコニー → ピノコ二一）。ゆるい照合ではカタカナにそろえる
    private static readonly Dictionary<char, char> KanjiLookalikes = new()
    {
        ['二'] = 'ニ', ['口'] = 'ロ', ['力'] = 'カ', ['工'] = 'エ', ['夕'] = 'タ', ['卜'] = 'ト', ['八'] = 'ハ',
    };

    /// <summary>
    /// 1. NFKC で全角・半角をそろえる
    /// 2. 空白と、無視する記号を取り除く
    /// 3. （ゆるい照合のみ）濁点・半濁点を外し、ひらがなをカタカナに、取り違えやすい漢字をカタカナにそろえる
    /// 4. ダッシュ類を「ー」にそろえる
    /// どの段階も1文字を1文字に置き換えるだけなので、strict と loose の結果は同じ長さになる。
    /// </summary>
    public static string ForMatching(string s, bool loose)
    {
        var n = s.Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(n.Length);
        foreach (var ch in n)
        {
            if (char.IsWhiteSpace(ch) || Ignorable.Contains(ch)) continue;
            var c = ch;
            if (loose)
            {
                c = StripVoicedMark(c);
                if (c is >= 'ぁ' and <= 'ゖ') c = (char)(c + ('ァ' - 'ぁ'));
                if (KanjiLookalikes.TryGetValue(c, out var k)) c = k;
            }
            if (DashLike.Contains(c)) c = 'ー';
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>検索用: ゆるい照合の正規化に加えて、英字の大小も無視する。</summary>
    public static string ForSearch(string s) => ForMatching(s, loose: true).ToLowerInvariant();

    private static char StripVoicedMark(char c)
    {
        if (c is < 'ぁ' or > 'ヺ') return c; // かな以外はそのまま
        var d = c.ToString().Normalize(NormalizationForm.FormD);
        return d.Length == 2 && d[1] is '゙' or '゚' ? d[0] : c;
    }
}
