using System.Text;
using HsrLoreOverlay.Db;

namespace HsrLoreOverlay.Ocr;

/// <summary>照合に使う表記。Key は正規化した文字列。Loose ならゆるい照合。</summary>
internal sealed record MatchSurface(string Text, string Key, bool Loose);

internal sealed record MatchTerm(DbTerm Term, IReadOnlyList<MatchSurface> Surfaces);

/// <summary>OCRの1単語。座標は元画像の座標系。</summary>
internal sealed record WordBox(string Text, Rectangle Box);

/// <summary>OCRの1行。</summary>
internal sealed record OcrLine(IReadOnlyList<WordBox> Words)
{
    public Rectangle Box { get; } = Words.Count == 0 ? Rectangle.Empty : Words.Skip(1).Aggregate(Words[0].Box, (a, w) => Rectangle.Union(a, w.Box));
}

/// <summary>画面上の用語の一致箇所。座標は元画像の座標系。改行をまたぐ用語は、行ごとに1つずつ作る。</summary>
internal sealed record Highlight(DbTerm Term, string SurfaceText, int KeyLength, Rectangle Box);

internal static class TermMatcher
{
    /// <summary>
    /// 照合に使う表記の一覧を作る。
    /// 正式名と通常の別名は、画面に出ている以上ハイライトする（開くとネタバレ警告が出る）。
    /// from で後の段階に指定された別名（名前そのものがネタバレ）は、進行度がそこに届くまで使わない。
    /// </summary>
    public static List<MatchTerm> BuildIndex(TermDb db, int progress)
    {
        var index = new List<MatchTerm>();
        foreach (var term in db.Terms)
        {
            var limit = Math.Max(progress, term.FirstAppears);
            var surfaces = term.Surfaces
                .Where(s => s.Ocr && s.From <= limit)
                .Select(s => CreateSurface(s.Text, term.Match))
                .Where(s => s.Key.Length > 0)
                .DistinctBy(s => (s.Key, s.Loose))
                .ToList();
            if (surfaces.Count > 0) index.Add(new MatchTerm(term, surfaces));
        }
        return index;
    }

    private static MatchSurface CreateSurface(string text, string mode)
    {
        var strict = TextNormalizer.ForMatching(text, loose: false);
        var loose = mode switch
        {
            "strict" => false,
            "loose" => true,
            _ => strict.Length >= TextNormalizer.MinLooseLength,
        };
        return new MatchSurface(text, loose ? TextNormalizer.ForMatching(text, loose: true) : strict, loose);
    }

    /// <summary>改行をまたぐ一致は、誤検出を避けるため、正規化後にこの文字数以上の表記だけにする。</summary>
    private const int MinAcrossLength = 3;

    /// <summary>
    /// OCRの各行に含まれる用語を探す。加えて、改行で切れた用語（例: 「スギライ」＋次の行の「ト。」）も探す。
    /// </summary>
    public static List<Highlight> FindInLines(IReadOnlyList<OcrLine> lines, IReadOnlyList<MatchTerm> index)
    {
        var result = new List<Highlight>();
        foreach (var line in lines)
        {
            foreach (var hit in FindHits(line.Words, index, boundary: null))
            {
                result.Add(new Highlight(hit.Term.Term, hit.Surface.Text, hit.Length, UnionBox(line.Words, hit.WordIndexes)));
            }
        }

        foreach (var line in lines)
        {
            if (FindContinuation(line, lines) is not { } next) continue;

            // 2行をつなげて、境目をまたぐ一致だけを取り出し、行ごとのハイライトに分ける
            var words = line.Words.Concat(next.Words).ToList();
            var boundary = line.Words.Sum(w => TextNormalizer.ForMatching(w.Text, loose: false).Length);
            foreach (var hit in FindHits(words, index, boundary))
            {
                var first = hit.WordIndexes.Where(i => i < line.Words.Count).ToList();
                var second = hit.WordIndexes.Where(i => i >= line.Words.Count).ToList();
                result.Add(new Highlight(hit.Term.Term, hit.Surface.Text, hit.Length, UnionBox(words, first)));
                result.Add(new Highlight(hit.Term.Term, hit.Surface.Text, hit.Length, UnionBox(words, second)));
            }
        }
        return result;
    }

    /// <summary>
    /// 改行で続く次の行を探す。すぐ下にあり（行の高さ1つ分以内）、文字の高さが近く、横の範囲が重なっている行。
    /// 左揃え（会話ログ）にも中央揃え（会話）にも当てはまる。
    /// </summary>
    private static OcrLine? FindContinuation(OcrLine line, IReadOnlyList<OcrLine> lines)
    {
        var a = line.Box;
        if (a.IsEmpty) return null;

        OcrLine? best = null;
        var bestGap = int.MaxValue;
        foreach (var other in lines)
        {
            var b = other.Box;
            if (ReferenceEquals(other, line) || b.IsEmpty) continue;
            var gap = b.Top - a.Bottom;
            if (b.Top <= a.Top + a.Height / 2 || gap < -a.Height / 4 || gap > a.Height) continue;
            if (b.Height < a.Height * 0.7 || b.Height > a.Height * 1.4) continue;
            if (b.Left >= a.Right || b.Right <= a.Left) continue;
            if (gap < bestGap)
            {
                best = other;
                bestGap = gap;
            }
        }
        return best;
    }

    private static Rectangle UnionBox(IReadOnlyList<WordBox> words, IEnumerable<int> indexes)
    {
        var box = Rectangle.Empty;
        foreach (var i in indexes) box = box.IsEmpty ? words[i].Box : Rectangle.Union(box, words[i].Box);
        return box;
    }

    private sealed record Hit(MatchTerm Term, MatchSurface Surface, int Length, IReadOnlyList<int> WordIndexes);

    /// <summary>
    /// 単語をつなげた文字列で照合し、一致した範囲にかかる単語の番号を返す。重なりは最長一致を優先する。
    /// boundary を指定したときは、その文字位置をまたぐ一致だけを返す。
    /// </summary>
    private static List<Hit> FindHits(IReadOnlyList<WordBox> words, IReadOnlyList<MatchTerm> index, int? boundary)
    {
        var strictText = new StringBuilder();
        var looseText = new StringBuilder();
        var owner = new List<int>();
        for (var w = 0; w < words.Count; w++)
        {
            var t = TextNormalizer.ForMatching(words[w].Text, loose: false);
            strictText.Append(t);
            looseText.Append(TextNormalizer.ForMatching(words[w].Text, loose: true));
            for (var k = 0; k < t.Length; k++) owner.Add(w);
        }
        var strict = strictText.ToString();
        var loose = looseText.ToString();

        var hits = new List<(int Start, int Length, MatchTerm Term, MatchSurface Surface)>();
        foreach (var term in index)
        {
            foreach (var surface in term.Surfaces)
            {
                if (boundary is not null && surface.Key.Length < MinAcrossLength) continue;
                var text = surface.Loose ? loose : strict;
                for (var i = text.IndexOf(surface.Key, StringComparison.Ordinal); i >= 0;
                     i = text.IndexOf(surface.Key, i + 1, StringComparison.Ordinal))
                {
                    if (boundary is { } b && (i >= b || i + surface.Key.Length <= b)) continue;
                    hits.Add((i, surface.Key.Length, term, surface));
                }
            }
        }

        var result = new List<Hit>();
        var coveredUntil = 0;
        foreach (var h in hits.OrderBy(h => h.Start).ThenByDescending(h => h.Length))
        {
            if (h.Start < coveredUntil) continue;
            coveredUntil = h.Start + h.Length;
            result.Add(new Hit(h.Term, h.Surface, h.Length, owner.Skip(h.Start).Take(h.Length).Distinct().ToList()));
        }
        return result;
    }

    /// <summary>
    /// 複数回のOCR（画像の種類違い）の結果を合わせる。同じ場所の一致は、長い表記のものを1つだけ残す。
    /// 同じ用語の枠どうしは、少しでも重なれば同じもの（読み方によって行の枠がずれることがある）。
    /// </summary>
    public static List<Highlight> Merge(IEnumerable<Highlight> highlights)
    {
        var accepted = new List<Highlight>();
        foreach (var h in highlights.OrderByDescending(h => h.KeyLength))
        {
            if (!accepted.Any(a => Overlaps(a.Box, h.Box) || (a.Term.Id == h.Term.Id && a.Box.IntersectsWith(h.Box))))
            {
                accepted.Add(h);
            }
        }
        return accepted.OrderBy(h => h.Box.Y).ThenBy(h => h.Box.X).ToList();
    }

    /// <summary>重なりが小さい方の矩形の半分を超えるか。</summary>
    private static bool Overlaps(Rectangle a, Rectangle b)
    {
        var i = Rectangle.Intersect(a, b);
        if (i.IsEmpty) return false;
        var overlap = (long)i.Width * i.Height;
        var smaller = Math.Min((long)a.Width * a.Height, (long)b.Width * b.Height);
        return overlap * 2 > smaller;
    }
}
