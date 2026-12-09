using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace HsrLoreOverlay.Ocr;

/// <summary>
/// OCR に渡す3種類の画像を作る（前処理の方式を比べた検証で、この3つに決めた）。
/// 1. そのまま
/// 2. RGBの最小値（白い文字だけが明るく残り、色のついた明るい背景は暗くなる）
/// 3. 2を二値化して白黒を反転（白い文字 → 黒、それ以外 → 白。模様のある明るい背景の上の文字に強い）
/// アプリ（OcrService）のほか、OCR の方式を比べる検証の道具も、このファイルをリンクで取り込んでそのまま使う。
/// </summary>
internal static class OcrPreprocessor
{
    public enum Variant { Original, MinChannel, Binarized }

    /// <summary>作る画像の種類と、<see cref="Prepare"/> の出力の並び。</summary>
    public static readonly Variant[] Variants = [Variant.Original, Variant.MinChannel, Variant.Binarized];

    /// <summary>二値化のしきい値（RGBの最小値がこれより大きい画素を文字とみなす）。</summary>
    public const byte BinarizeThreshold = 210;

    /// <summary>
    /// 画像を幅 w・高さ h に縮小しながら、3種類の画像（BGRA。並びは <see cref="Variants"/> と同じ）を一度に作り、dest の各領域（w*h*4 バイト）に書く。
    /// 出力の各画素は、元画像の対応する範囲の平均（面積平均）。拡大はしない（w・h は元画像の幅・高さ以下）。
    /// RGBの最小値と二値化は、縮小前の画素ごとに計算する（縮小してから二値化すると、細い線が背景と混ざって消える）。
    /// </summary>
    public static unsafe void Prepare(Bitmap src, int w, int h, nint[] dest)
    {
        int sw = src.Width, sh = src.Height;
        if (w > sw || h > sh) throw new ArgumentException("拡大はできません。");
        var xStart = Ranges(sw, w);
        var yStart = Ranges(sh, h);
        nint originalBase = dest[0], minChannelBase = dest[1], binarizedBase = dest[2];

        var data = src.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var scan0 = data.Scan0;
            var stride = data.Stride;
            // 出力の1行ずつ並列に処理する。作業用の配列はスレッドごとに使い回す
            Parallel.For(0, h,
                () => (Sums: new int[w * 5], Row: new byte[sw * 4]),
                (y, _, buf) =>
                {
                    var (sums, row) = buf;
                    Array.Clear(sums);
                    for (var sy = yStart[y]; sy < yStart[y + 1]; sy++)
                    {
                        Marshal.Copy(scan0 + sy * stride, row, 0, sw * 4);
                        for (var x = 0; x < w; x++)
                        {
                            int b = 0, g = 0, r = 0, m = 0, k = 0;
                            for (var sx = xStart[x]; sx < xStart[x + 1]; sx++)
                            {
                                var p = sx * 4;
                                int pb = row[p], pg = row[p + 1], pr = row[p + 2];
                                var pm = Math.Min(pb, Math.Min(pg, pr));
                                b += pb; g += pg; r += pr; m += pm;
                                if (pm <= BinarizeThreshold) k += 255; // 白い文字 → 黒、それ以外 → 白
                            }
                            var s = x * 5;
                            sums[s] += b; sums[s + 1] += g; sums[s + 2] += r; sums[s + 3] += m; sums[s + 4] += k;
                        }
                    }

                    var rows = yStart[y + 1] - yStart[y];
                    var rowOffset = (nint)y * w * 4;
                    var original = new Span<byte>((byte*)(originalBase + rowOffset), w * 4);
                    var minChannel = new Span<byte>((byte*)(minChannelBase + rowOffset), w * 4);
                    var binarized = new Span<byte>((byte*)(binarizedBase + rowOffset), w * 4);
                    for (var x = 0; x < w; x++)
                    {
                        var n = rows * (xStart[x + 1] - xStart[x]);
                        var s = x * 5;
                        var d = x * 4;
                        original[d] = (byte)((sums[s] + n / 2) / n);
                        original[d + 1] = (byte)((sums[s + 1] + n / 2) / n);
                        original[d + 2] = (byte)((sums[s + 2] + n / 2) / n);
                        minChannel[d] = minChannel[d + 1] = minChannel[d + 2] = (byte)((sums[s + 3] + n / 2) / n);
                        binarized[d] = binarized[d + 1] = binarized[d + 2] = (byte)((sums[s + 4] + n / 2) / n);
                        original[d + 3] = minChannel[d + 3] = binarized[d + 3] = 255;
                    }
                    return buf;
                },
                _ => { });
        }
        finally
        {
            src.UnlockBits(data);
        }
    }

    /// <summary>元の長さ n を m 個に分けたときの区切り（m+1 個。i 番目の範囲は [r[i], r[i+1])）。</summary>
    private static int[] Ranges(int n, int m)
    {
        var r = new int[m + 1];
        for (var i = 0; i <= m; i++) r[i] = (int)((long)i * n / m);
        return r;
    }
}
