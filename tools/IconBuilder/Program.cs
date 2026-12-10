// exe のアイコン（.ico）を、通知領域のアイコンと同じ描く処理（Ui/AppIcon.cs）で作る。
// 使い方: dotnet run --project tools/IconBuilder -- <.ico の出力> [--preview <見本の出力フォルダー>]
//         dotnet run --project tools/IconBuilder -- --check <.ico>
// 例:     dotnet run --project tools/IconBuilder -- src/HsrLoreOverlay/AppIcon.ico --preview $env:TEMP\hsr-lore-icon
// --preview では、小さい大きさを暗い地と明るい地に置いた画像、.ico から読み戻した各大きさ、
// 表示倍率 150% の通知領域の大きさ（24 ピクセル）、ダイアログのタスクバーのアイコンを、拡大した見本と一緒に PNG に書き出す。
// --check では、.ico を作り直さずに、今の描く処理で描いた各大きさと画素で比べる（図柄を変えたのに .ico を作り直し忘れていないか。
// GitHub Actions の APP-CI-08）。大きさの並びが違うか、どこかの画素が許す差を超えたら、終了コード 1。
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using HsrLoreOverlay.Ui;

// .ico に入れる大きさ（エクスプローラーの表示と、表示倍率 100%〜200% のウィンドウの小さいアイコン・大きいアイコン）
int[] sizes = [16, 20, 24, 32, 40, 48, 64, 256];

Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args is ["--check", var checkPath])
    return Check(Path.GetFullPath(checkPath), sizes) ? 0 : 1;
if (args.Length is not (1 or 3) || (args.Length == 3 && args[1] != "--preview") || args[0].StartsWith("--"))
{
    Console.Error.WriteLine("使い方: IconBuilder <.ico の出力> [--preview <見本の出力フォルダー>]");
    Console.Error.WriteLine("        IconBuilder --check <.ico>");
    return 2;
}

var icoPath = Path.GetFullPath(args[0]);
Directory.CreateDirectory(Path.GetDirectoryName(icoPath)!);
WriteIco(icoPath, sizes);
Console.WriteLine($"{icoPath}（{new FileInfo(icoPath).Length:N0} バイト、{string.Join("・", sizes)}）");

if (args.Length == 3)
{
    var dir = Path.GetFullPath(args[2]);
    Directory.CreateDirectory(dir);
    WritePreviews(dir, icoPath);
    Console.WriteLine($"見本: {dir}");
}
return 0;

// .ico の各大きさを、今の描く処理で描いたものと画素で比べる。
// バイトでは比べない（PNG の圧縮や、アンチエイリアスの端の色が、Windows の版によって少し変わることがあるため）。
// 色は透明度を掛けた値で比べる（ほとんど透明な画素の色の違いは、見た目に出ないため）
static bool Check(string path, int[] sizes)
{
    // 1つの画素の、チャンネルごと（青・緑・赤・透明度）に許す差（0〜255 の段階）。
    // アンチエイリアスの端の小さな違いは許し、図柄・色・大きさを変えたときの違い（端で数十〜百数十段階、面全体で数段階以上）は見つける
    const int Tolerance = 8;

    if (!File.Exists(path))
    {
        Console.WriteLine($"{path} がありません");
        return false;
    }
    var frames = ReadFrames(path);
    var ok = true;
    var actual = frames.Select(f => f.Size).ToArray();
    if (!actual.SequenceEqual(sizes))
    {
        Console.WriteLine($"大きさの並びが違います: .ico は {string.Join("・", actual)}、作るのは {string.Join("・", sizes)}");
        ok = false;
    }
    foreach (var (size, image) in frames)
    {
        using (image)
        {
            if (!sizes.Contains(size)) continue;
            using var expected = AppIcon.Render(size);
            var a = Pixels(image);
            var b = Pixels(expected);
            int max = 0, over = 0;
            for (var i = 0; i < a.Length; i += 4)
            {
                var worst = 0;
                for (var c = 0; c < 4; c++)
                {
                    // c = 3 は透明度そのもの、0〜2 は透明度を掛けた色
                    var va = c == 3 ? a[i + 3] : a[i + c] * a[i + 3] / 255;
                    var vb = c == 3 ? b[i + 3] : b[i + c] * b[i + 3] / 255;
                    worst = Math.Max(worst, Math.Abs(va - vb));
                }
                max = Math.Max(max, worst);
                if (worst > Tolerance) over++;
            }
            var pass = over == 0;
            ok &= pass;
            Console.WriteLine($"  {size,3}: {(pass ? "OK" : "NG")}（いちばん大きい差 {max} 段階、{Tolerance} 段階を超えた画素 {over} / {size * size}）");
        }
    }
    Console.WriteLine(ok ? $"{path} は、今の描く処理と同じ図柄です"
                         : $"{path} が、今の描く処理と違います。図柄を変えたら、作り直してコミットしてください: " +
                           "dotnet run --project tools/IconBuilder -- src/HsrLoreOverlay/AppIcon.ico");
    return ok;
}

// 画素を BGRA（透明度を掛けていない値）の並びで取り出す
static byte[] Pixels(Bitmap bmp)
{
    var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var bytes = new byte[bmp.Width * bmp.Height * 4];
    for (var y = 0; y < bmp.Height; y++)
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * bmp.Width * 4, bmp.Width * 4);
    bmp.UnlockBits(data);
    return bytes;
}

// .ico の各大きさを、書いた順に画像として読む（PNG はそのまま、BMP は 32 ビットの色の部分を読む。透明のマスクは使わない）
static List<(int Size, Bitmap Image)> ReadFrames(string path)
{
    var ico = File.ReadAllBytes(path);
    var frames = new List<(int, Bitmap)>();
    for (var i = 0; i < BitConverter.ToUInt16(ico, 4); i++)
    {
        var entry = 6 + 16 * i;
        var s = ico[entry] == 0 ? 256 : ico[entry];
        var length = BitConverter.ToInt32(ico, entry + 8);
        var offset = BitConverter.ToInt32(ico, entry + 12);
        Bitmap bmp;
        if (ico.AsSpan(offset, 4).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47 }))
        {
            using var ms = new MemoryStream(ico, offset, length);
            using var png = Image.FromStream(ms);
            bmp = new Bitmap(png);
        }
        else
        {
            var header = BitConverter.ToInt32(ico, offset);
            if (BitConverter.ToUInt16(ico, offset + 14) != 32)
                throw new InvalidDataException($".ico の {s} が 32 ビットの BMP ではありません");
            bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            for (var y = 0; y < s; y++) // 下の行から並んでいる
                System.Runtime.InteropServices.Marshal.Copy(ico, offset + header + (s - 1 - y) * s * 4, data.Scan0 + y * data.Stride, s * 4);
            bmp.UnlockBits(data);
        }
        frames.Add((s, bmp));
    }
    return frames;
}

// 256 は PNG、それより小さい大きさは、古い読み手でも読める 32 ビットの BMP（透明度つき）で入れる
static void WriteIco(string path, int[] sizes)
{
    var images = sizes.Select(s =>
    {
        using var bmp = AppIcon.Render(s);
        return s >= 256 ? Png(bmp) : Dib(bmp);
    }).ToList();

    using var w = new BinaryWriter(File.Create(path));
    w.Write((ushort)0);            // 予約
    w.Write((ushort)1);            // アイコン
    w.Write((ushort)sizes.Length);
    var offset = 6 + 16 * sizes.Length;
    for (var i = 0; i < sizes.Length; i++)
    {
        var side = (byte)(sizes[i] >= 256 ? 0 : sizes[i]); // 256 は 0 と書く
        w.Write(side);             // 幅
        w.Write(side);             // 高さ
        w.Write((byte)0);          // パレットの色数
        w.Write((byte)0);          // 予約
        w.Write((ushort)1);        // 面の数
        w.Write((ushort)32);       // 1ピクセルのビット数
        w.Write(images[i].Length);
        w.Write(offset);
        offset += images[i].Length;
    }
    foreach (var image in images) w.Write(image);
}

static byte[] Png(Bitmap bmp)
{
    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    return ms.ToArray();
}

// .ico の中の BMP: 情報ヘッダー（高さは色と透明のマスクの2つ分）、下の行から並べた BGRA、1ビットの透明のマスク
static byte[] Dib(Bitmap bmp)
{
    var s = bmp.Width;
    var maskStride = (s + 31) / 32 * 4;
    using var ms = new MemoryStream();
    using var w = new BinaryWriter(ms);
    w.Write(40);
    w.Write(s);
    w.Write(s * 2);
    w.Write((ushort)1);
    w.Write((ushort)32);
    w.Write(0);                    // 圧縮なし
    w.Write(s * s * 4 + maskStride * s);
    w.Write(0); w.Write(0); w.Write(0); w.Write(0);

    var data = bmp.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var pixels = new byte[data.Stride * s];
    System.Runtime.InteropServices.Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
    bmp.UnlockBits(data);
    for (var y = s - 1; y >= 0; y--) w.Write(pixels, y * data.Stride, s * 4);
    var row = new byte[maskStride];
    for (var y = s - 1; y >= 0; y--)
    {
        Array.Clear(row);
        for (var x = 0; x < s; x++)
            if (pixels[y * data.Stride + x * 4 + 3] == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
        w.Write(row);
    }
    w.Flush();
    return ms.ToArray();
}

static void WritePreviews(string dir, string icoPath)
{
    // 暗い地・明るい地（Windows 11 のタスクバーの色に近いもの）
    Color[] backs = [Color.FromArgb(32, 32, 32), Color.FromArgb(243, 243, 243)];

    // 1. 小さい大きさを、等倍と、ピクセルが見えるよう 8 倍にして並べる
    int[] small = [16, 20, 24, 32, 48];
    SaveSheet(Path.Combine(dir, "sizes-dark-light.png"), backs, small.Select(s => (s, AppIcon.Render(s))).ToList(), 8);

    // 2. 書き出した .ico から各大きさを読み戻す（大きさが入っていて、透明が保たれているか）
    var frames = ReadFrames(icoPath);
    SaveSheet(Path.Combine(dir, "ico-frames.png"), backs, frames, 2);

    // 3. 表示倍率 150% の通知領域の大きさ（24 ピクセル）。アプリと同じく、アイコンにしてから描く
    using (var tray = AppIcon.Create(24))
        SaveSheet(Path.Combine(dir, "tray-150.png"), backs, [(24, tray.ToBitmap())], 10);

    // 4. ダイアログのタスクバーのアイコン（アプリは exe に埋め込んだ .ico から 256 を除いて読む）。フォームと同じく、大きさを選んで取り出す
    using (var window = new Icon(icoPath))
    {
        var picks = new List<(int, Bitmap)>();
        foreach (var s in new[] { 16, 20, 24, 32, 40, 48, 64 })
        {
            using var pick = new Icon(window, s, s);
            picks.Add((s, pick.ToBitmap()));
        }
        SaveSheet(Path.Combine(dir, "window-icon.png"), backs, picks, 2);
    }
}

// 地の色ごとに1行。各大きさを等倍で置き、その下に zoom 倍に拡大したものを置く
static void SaveSheet(string path, Color[] backs, List<(int Size, Bitmap Image)> items, int zoom)
{
    const int Pad = 12;
    var rowHeight = Pad + items.Max(i => i.Size) + Pad + items.Max(i => i.Size * zoom) + Pad;
    var width = Pad + items.Sum(i => Math.Max(i.Size, i.Size * zoom) + Pad);
    using var sheet = new Bitmap(width, rowHeight * backs.Length);
    using (var g = Graphics.FromImage(sheet))
    {
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        for (var r = 0; r < backs.Length; r++)
        {
            var top = r * rowHeight;
            using (var b = new SolidBrush(backs[r])) g.FillRectangle(b, 0, top, width, rowHeight);
            var x = Pad;
            foreach (var (size, image) in items)
            {
                g.DrawImage(image, new Rectangle(x, top + Pad, size, size));
                var zoomTop = top + Pad + items.Max(i => i.Size) + Pad;
                g.DrawImage(image, new Rectangle(x, zoomTop, size * zoom, size * zoom));
                x += Math.Max(size, size * zoom) + Pad;
            }
        }
    }
    sheet.Save(path, ImageFormat.Png);
    foreach (var (_, image) in items) image.Dispose();
}
