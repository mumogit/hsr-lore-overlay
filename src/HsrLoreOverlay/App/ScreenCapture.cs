using System.Drawing.Imaging;

namespace HsrLoreOverlay.App;

internal static class ScreenCapture
{
    /// <summary>前面のウィンドウ（ゲーム）があるモニターを取り込む。座標は物理ピクセル。</summary>
    public static (Bitmap Image, Rectangle Bounds) CaptureForegroundMonitor()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        var screen = foreground != IntPtr.Zero ? Screen.FromHandle(foreground) : Screen.PrimaryScreen;
        var bounds = (screen ?? throw new InvalidOperationException("モニターが見つかりません。")).Bounds;

        var image = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(image))
        {
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
        }
        return (image, bounds);
    }

    /// <summary>画像ファイルを読む（動作確認用）。ファイルをロックしないようにコピーする。</summary>
    public static Bitmap LoadImage(string path)
    {
        using var stream = File.OpenRead(path);
        using var image = Image.FromStream(stream);
        var copy = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(copy))
        {
            g.DrawImage(image, new Rectangle(0, 0, image.Width, image.Height), new Rectangle(0, 0, image.Width, image.Height), GraphicsUnit.Pixel);
        }
        return copy;
    }
}
