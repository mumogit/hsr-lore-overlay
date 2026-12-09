using System.Diagnostics;
using static HsrLoreOverlay.Ocr.OcrPreprocessor;

namespace HsrLoreOverlay.Ocr;

/// <param name="Lines">
/// 前処理の種類ごとに読んだ行と単語（座標は元画像の座標系）。静止画をドラッグで囲んだ所の文字を集めるのに使う。
/// オーバーレイを開いているあいだだけ持ち、閉じたら捨てる（数百語ほどで小さい）。
/// </param>
internal sealed record OcrRunResult(
    IReadOnlyList<Highlight> Highlights,
    IReadOnlyList<IReadOnlyList<OcrLine>> Lines,
    int LineCount,
    TimeSpan PrepareTime,
    TimeSpan OcrTime,
    TimeSpan TotalTime);

internal sealed class OcrUnavailableException(string message) : Exception(message);

/// <summary>
/// Windows標準OCRで画面を読み、用語を照合する。
/// 画面を高さ1080px相当に縮小し、3種類の画像（そのまま、RGBの最小値、二値化。<see cref="OcrPreprocessor"/>）を
/// 並列に読んで結果を合わせる（OCR の方式を比べた検証の結果）。
/// OCR の API は WinRtOcr で直接呼ぶ（C#/WinRT の投影を同梱しないため）。
/// </summary>
internal sealed class OcrService(string languageTag)
{
    /// <summary>この高さを目安に縮小する（4Kなら1/2。これより小さい画面は等倍）。</summary>
    private const double TargetHeight = 1080;

    private readonly Lock _lock = new();
    private WinRtOcr.Engine[]? _engines;

    private WinRtOcr.Engine[] GetEngines()
    {
        lock (_lock)
        {
            if (_engines is not null) return _engines;

            if (!WinRtOcr.IsLanguageSupported(languageTag))
            {
                throw new OcrUnavailableException(
                    "日本語のOCRがWindowsに入っていません。設定の「時刻と言語 → 言語と地域」で、日本語の言語パック（光学式文字認識）を追加してください。");
            }

            // 並列に読むため、画像の種類ごとにエンジンを分ける
            _engines = Variants
                .Select(_ => WinRtOcr.Engine.TryCreate(languageTag)
                             ?? throw new OcrUnavailableException("OCRエンジンを作成できませんでした。"))
                .ToArray();
            return _engines;
        }
    }

    /// <summary>画像を読み、用語の一致箇所を返す。画像はこの処理が終わるまで変更・破棄しないこと。</summary>
    public Task<OcrRunResult> RunAsync(Bitmap image, IReadOnlyList<MatchTerm> index) => Task.Run(async () =>
    {
        var total = Stopwatch.StartNew();
        var engines = GetEngines();
        var scale = Math.Min(1.0, TargetHeight / image.Height);

        var width = Math.Max(1, (int)Math.Round(image.Width * scale));
        var height = Math.Max(1, (int)Math.Round(image.Height * scale));
        var bitmaps = new WinRtOcr.Bitmap?[Variants.Length];
        try
        {
            // 3種類の画像を、OCR に渡す領域へ直接書いてから、OCR に渡す画像にする（書いた領域はすぐに返す）
            var buffers = new WinRtOcr.PixelBuffer?[Variants.Length];
            try
            {
                for (var i = 0; i < Variants.Length; i++) buffers[i] = new WinRtOcr.PixelBuffer(width * height * 4);
                Prepare(image, width, height, buffers.Select(b => b!.Address).ToArray());
                for (var i = 0; i < Variants.Length; i++) bitmaps[i] = buffers[i]!.ToBitmap(width, height);
            }
            finally
            {
                foreach (var b in buffers) b?.Dispose();
            }
            var prepareTime = total.Elapsed;

            var results = await Task.WhenAll(Variants.Select((_, i) => engines[i].RecognizeAsync(bitmaps[i]!)));
            var ocrTime = total.Elapsed - prepareTime;

            var highlights = new List<Highlight>();
            var allLines = new List<IReadOnlyList<OcrLine>>(results.Length);
            var lineCount = 0;
            foreach (var result in results)
            {
                var toImage = BoxMapper(result.TextAngle, width, height, scale);
                var lines = result.Lines
                    .Select(line => new OcrLine(line.Select(w => new WordBox(w.Text, toImage(w))).ToList()))
                    .ToList();
                highlights.AddRange(TermMatcher.FindInLines(lines, index));
                allLines.Add(lines);
                lineCount += lines.Count;
            }

            return new OcrRunResult(TermMatcher.Merge(highlights), allLines, lineCount, prepareTime, ocrTime, total.Elapsed);
        }
        finally
        {
            foreach (var b in bitmaps) b?.Dispose();
        }
    });

    /// <summary>
    /// OCRの単語の枠を、元画像の座標に変換する関数を返す。
    /// OCRは文字が傾いていると判断すると（背景の斜めの模様などで誤って判断することもある）、傾きを直した座標で枠を返す。
    /// その場合は、画像の中心のまわりに傾きの分だけ回して戻す。
    /// </summary>
    private static Func<WinRtOcr.Word, Rectangle> BoxMapper(double? textAngle, int width, int height, double scale)
    {
        var angle = (textAngle ?? 0) * Math.PI / 180;
        var (sin, cos) = Math.SinCos(angle);
        double cx = width / 2.0, cy = height / 2.0;
        return r =>
        {
            double x = r.X, y = r.Y;
            if (angle != 0)
            {
                var dx = r.X + r.Width / 2 - cx;
                var dy = r.Y + r.Height / 2 - cy;
                x = cx + dx * cos - dy * sin - r.Width / 2;
                y = cy + dx * sin + dy * cos - r.Height / 2;
            }
            return new Rectangle(
                (int)Math.Floor(x / scale),
                (int)Math.Floor(y / scale),
                (int)Math.Ceiling(r.Width / scale),
                (int)Math.Ceiling(r.Height / scale));
        };
    }
}
