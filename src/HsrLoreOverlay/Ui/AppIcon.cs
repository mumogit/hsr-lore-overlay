using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using HsrLoreOverlay.App;

namespace HsrLoreOverlay.Ui;

/// <summary>
/// アプリのアイコン（金の丸に、開いた本）。画像ファイルを同梱しないよう、図形で描く。
/// 通知領域のアイコンは起動時にここで描き、exe のアイコン（AppIcon.ico）は tools/IconBuilder がここで描いて作る。
/// </summary>
internal static class AppIcon
{
    // 図柄は、丸の半径を 40 とし、中心を原点にした座標で決める（左のページ。右のページは左右対称）
    private const float Radius = 40f;
    private const float Inner = 3f;      // ページの内側の端（のどの半分の幅）
    private const float Outer = 26f;     // ページの外側の端
    private const float OuterTop = -17f, OuterBottom = 15f;
    private const float InnerTop = -12f, InnerBottom = 20f;

    /// <summary>これより小さいときは、角をピクセルにそろえ、のどを1ピクセル以上空ける（ぼやけて潰れないように）。</summary>
    private const int SnapBelow = 48;

    /// <summary>(0, 0) から size × size の正方形に描く。背景は塗らない（丸の外は透明のまま）。</summary>
    public static void Draw(Graphics g, int size)
    {
        var smoothing = g.SmoothingMode;
        var offset = g.PixelOffsetMode;
        // ピクセル i が [i, i+1] を覆うように描く（丸がちょうど size に収まり、ピクセルの境目にそろえられる）
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;

        using (var gold = new SolidBrush(Theme.Gold))
            g.FillEllipse(gold, 0, 0, size, size);

        var c = size / 2f;
        var k = size / (Radius * 2);
        // ページの横の位置（左のページの外側・内側、右のページの内側・外側）と、縦の位置（中心から）
        float leftOuter, leftInner, rightInner, rightOuter;
        float outerTop = OuterTop * k, outerBottom = OuterBottom * k, innerTop = InnerTop * k, innerBottom = InnerBottom * k;
        if (size < SnapBelow)
        {
            // ページの幅とのどを、それぞれ整数のピクセルにして並べる（のどは1ピクセル以上）。
            // 大きさとのどの偶奇が合わず、本を真ん中に置けないとき（16 ピクセルののど1ピクセルなど）は、半ピクセル左に寄せる
            var gutter = Math.Max(1, Round(Inner * 2 * k));
            var page = Math.Max(1, Round((Outer - Inner) * k));
            leftOuter = MathF.Floor((size - (page * 2 + gutter)) / 2);
            leftInner = leftOuter + page;
            rightInner = leftInner + gutter;
            rightOuter = rightInner + page;
            outerTop = Snap(c, outerTop);
            outerBottom = Snap(c, outerBottom);
            innerTop = Snap(c, innerTop);
            innerBottom = Snap(c, innerBottom);
        }
        else
        {
            leftOuter = c - Outer * k;
            leftInner = c - Inner * k;
            rightInner = c + Inner * k;
            rightOuter = c + Outer * k;
        }

        using var back = new SolidBrush(Theme.Back);
        g.FillPolygon(back, new PointF[]
        {
            new(leftInner, c + innerTop), new(leftOuter, c + outerTop),
            new(leftOuter, c + outerBottom), new(leftInner, c + innerBottom),
        });
        g.FillPolygon(back, new PointF[]
        {
            new(rightInner, c + innerTop), new(rightOuter, c + outerTop),
            new(rightOuter, c + outerBottom), new(rightInner, c + innerBottom),
        });

        g.SmoothingMode = smoothing;
        g.PixelOffsetMode = offset;
    }

    /// <summary>size × size の透明な地に描いた画像。</summary>
    public static Bitmap Render(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        Draw(g, size);
        return bmp;
    }

    /// <summary>size × size のアイコン（通知領域のアイコン。画像ファイルを読まずに描く）。</summary>
    public static Icon Create(int size)
    {
        using var bmp = Render(size);
        var handle = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(handle);
        }
    }

    /// <summary>exe に埋め込んだアイコン（csproj の ApplicationIcon）のリソースの番号。</summary>
    private const int ResourceId = 32512;
    private const int RT_ICON = 3, RT_GROUP_ICON = 14;

    /// <summary>
    /// ウィンドウのアイコン（ダイアログのタスクバーのボタン）。WinForms のフォームは exe のアイコンを使わず、既定のアイコンを出すので渡す。
    /// 描かずに exe に埋め込んだアイコンから読む（描くと、待機中のメモリが増える）。表示倍率に合う大きさを選べるよう、256 より小さい大きさをまとめる。
    /// exe にアイコンがないとき（確認用の道具から開いたとき）は null。
    /// </summary>
    public static Icon? LoadWindowIcon()
    {
        var module = NativeMethods.GetModuleHandle(null);
        var group = ReadResource(module, ResourceId, RT_GROUP_ICON);
        if (group is null || group.Length < 6) return null;

        // exe の中の形（GRPICONDIR: 6 バイトの見出しと、14 バイトの項目。項目は画像の番号を持つ）を、.ico の形（16 バイトの項目。画像の位置を持つ）に組み直す
        var frames = new List<(byte[] Entry, byte[] Image)>();
        for (var i = 0; i < BitConverter.ToUInt16(group, 4) && 6 + 14 * (i + 1) <= group.Length; i++)
        {
            var entry = group.AsSpan(6 + 14 * i, 14);
            if (entry[0] == 0) continue; // 256（ウィンドウには使わない）
            var image = ReadResource(module, BitConverter.ToUInt16(entry[12..]), RT_ICON);
            if (image is not null) frames.Add((entry[..12].ToArray(), image));
        }
        if (frames.Count == 0) return null;

        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write((ushort)0);
            w.Write((ushort)1);
            w.Write((ushort)frames.Count);
            var offset = 6 + 16 * frames.Count;
            foreach (var (entry, image) in frames)
            {
                w.Write(entry, 0, 8);          // 幅・高さ・色数・予約・面の数・ビット数
                w.Write(image.Length);
                w.Write(offset);
                offset += image.Length;
            }
            foreach (var (_, image) in frames) w.Write(image);
        }
        ms.Position = 0;
        return new Icon(ms);
    }

    private static byte[]? ReadResource(IntPtr module, int id, int type)
    {
        var found = NativeMethods.FindResource(module, (IntPtr)id, (IntPtr)type);
        if (found == IntPtr.Zero) return null;
        var size = NativeMethods.SizeofResource(module, found);
        var data = NativeMethods.LockResource(NativeMethods.LoadResource(module, found));
        if (data == IntPtr.Zero || size <= 0) return null;
        var bytes = new byte[size];
        Marshal.Copy(data, bytes, 0, size);
        return bytes;
    }

    private static float Round(float v) => MathF.Round(v, MidpointRounding.AwayFromZero);

    /// <summary>中心からの縦の距離を、角がピクセルの境目に来るようにそろえる。</summary>
    private static float Snap(float c, float d) => Round(c + d) - c;
}
