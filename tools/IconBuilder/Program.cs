// exe のアイコン（.ico）を、通知領域のアイコンと同じ描く処理（Ui/AppIcon.cs）で作る。
// 使い方: dotnet run --project tools/IconBuilder -- <.ico の出力> [--preview <見本の出力フォルダー>]
// 例:     dotnet run --project tools/IconBuilder -- src/HsrLoreOverlay/AppIcon.ico --preview $env:TEMP\hsr-lore-icon
// --preview では、小さい大きさを暗い地と明るい地に置いた画像、.ico から読み戻した各大きさ、
// 表示倍率 150% の通知領域の大きさ（24 ピクセル）、ダイアログのタスクバーのアイコンを、拡大した見本と一緒に PNG に書き出す。
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using HsrLoreOverlay.Ui;

// .ico に入れる大きさ（エクスプローラーの表示と、表示倍率 100%〜200% のウィンドウの小さいアイコン・大きいアイコン）
int[] sizes = [16, 20, 24, 32, 40, 48, 64, 256];

Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args.Length is not (1 or 3) || (args.Length == 3 && args[1] != "--preview"))
{
    Console.Error.WriteLine("使い方: IconBuilder <.ico の出力> [--preview <見本の出力フォルダー>]");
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

    // 2. 書き出した .ico から各大きさを読み戻す（大きさが入っていて、透明が保たれているか）。
    // System.Drawing の Icon は PNG で入れた大きさを選ばないので、PNG はそのまま画像として読む
    var frames = new List<(int, Bitmap)>();
    var ico = File.ReadAllBytes(icoPath);
    for (var i = 0; i < BitConverter.ToUInt16(ico, 4); i++)
    {
        var entry = 6 + 16 * i;
        var s = ico[entry] == 0 ? 256 : ico[entry];
        var offset = BitConverter.ToInt32(ico, entry + 12);
        Bitmap bmp;
        if (ico.AsSpan(offset, 4).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47 }))
        {
            using var ms = new MemoryStream(ico, offset, BitConverter.ToInt32(ico, entry + 8));
            using var png = Image.FromStream(ms);
            bmp = new Bitmap(png);
        }
        else
        {
            using var icon = new Icon(icoPath, s, s);
            bmp = icon.ToBitmap();
        }
        if (bmp.Width != s) Console.WriteLine($"  .ico の {s} を読めない（{bmp.Width} を読んだ）");
        frames.Add((s, bmp));
    }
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
