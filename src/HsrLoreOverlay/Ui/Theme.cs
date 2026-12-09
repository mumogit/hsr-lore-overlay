using System.Drawing.Drawing2D;

namespace HsrLoreOverlay.Ui;

/// <summary>
/// 配色と飾りの描き方。夜空のような薄い黒に、くすんだ金を合わせる。
/// ゲームの画像・ロゴ・フォントは使わず、線と図形はすべてここで描く。
/// </summary>
internal static class Theme
{
    public const string FontFamily = "Yu Gothic UI";

    // 面
    public static readonly Color Back = Color.FromArgb(18, 18, 18);        // パネル・ダイアログの地
    public static readonly Color Back2 = Color.FromArgb(24, 23, 21);       // 入力欄・スイッチの地
    public static readonly Color Hover = Color.FromArgb(30, 28, 24);       // 選択中・マウスが乗った行
    public static readonly Color ButtonBack = Color.FromArgb(22, 22, 22);
    public static readonly Color ButtonBackStrong = Color.FromArgb(36, 33, 27); // 決定ボタン・選択中のボタン
    public static readonly Color SpoilerBack = Color.FromArgb(34, 25, 20);

    // 線
    public static readonly Color Border = Color.FromArgb(74, 68, 56);      // 枠
    public static readonly Color BorderInner = Color.FromArgb(32, 30, 27); // 枠の内側のもう1本
    public static readonly Color Line = Color.FromArgb(106, 97, 80);       // 飾りの罫線
    public static readonly Color Ornament = Color.FromArgb(138, 128, 108); // 罫線の円・フォーカス中の枠
    public static readonly Color Dots = Color.FromArgb(58, 55, 47);        // 点線の区切り
    public static readonly Color GoldBorder = Color.FromArgb(196, 180, 148); // 決定ボタンの枠

    // 文字
    public static readonly Color Gold = Color.FromArgb(212, 193, 156);     // 見出し・強調
    public static readonly Color TextBright = Color.FromArgb(237, 224, 192); // 選択中の文字・入力した文字
    public static readonly Color Text = Color.FromArgb(217, 204, 174);     // 本文
    public static readonly Color OldText = Color.FromArgb(168, 157, 132);  // 古い段階の本文
    public static readonly Color SubText = Color.FromArgb(147, 136, 113);  // 補足
    public static readonly Color ButtonText = Color.FromArgb(184, 172, 146);
    public static readonly Color Future = Color.FromArgb(90, 84, 72);      // 進行度より先・押せない
    public static readonly Color Link = Color.FromArgb(226, 201, 142);
    public static readonly Color Warning = Color.FromArgb(214, 146, 110);  // ネタバレ・終了・エラー
    public static readonly Color WarningBorder = Color.FromArgb(120, 82, 62);

    // 静止画の上に描くもの（ゲーム画面の上で見分けやすさを優先し、色は変えない）
    public static readonly Color Dim = Color.FromArgb(70, 0, 0, 0);
    public static readonly Color HighlightFill = Color.FromArgb(56, 255, 210, 70);
    public static readonly Color HighlightHoverFill = Color.FromArgb(110, 255, 210, 70);
    public static readonly Color HighlightBorder = Color.FromArgb(235, 255, 204, 64);
    public static readonly Color SelectedBorder = Color.FromArgb(255, 110, 220, 255);
    public static readonly Color SelectionFill = Color.FromArgb(36, 212, 193, 156); // 静止画をドラッグで囲んでいる四角の地（枠は Gold の点線）
    public static readonly Color StatusBack = Color.FromArgb(232, 18, 18, 18);

    /// <summary>ハイライトの濃さ（設定の highlight_strength）を、色の不透明度に掛ける。</summary>
    public static Color WithStrength(Color color, double strength) =>
        Color.FromArgb(Math.Clamp((int)Math.Round(color.A * strength), 0, 255), color);

    /// <summary>ピクセル単位のフォント（モニターごとのDPIに合わせて呼び出し側で拡大する）。</summary>
    public static Font Font(float px, FontStyle style = FontStyle.Regular) => new(FontFamily, px, style, GraphicsUnit.Pixel);

    /// <summary>
    /// フォントを作り直す必要があるか（まだないか、大きさが違うとき）。
    /// 同じ大きさのフォントを作り直してはいけない: Control.Font は、同じ値（Equals）のフォントを入れても替わらず古いものを使い続けるので、
    /// 古いものを捨てると、描くときに例外（Parameter is not valid）になる。
    /// </summary>
    public static bool NeedsFont(Font? font, float px) => font is null || Math.Abs(font.Size - px) > 0.001f;

    public static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>細い金の枠。inset &gt; 0 なら、その内側にもう1本暗い線を引く。</summary>
    public static void DrawFrame(Graphics g, Rectangle r, int inset)
    {
        using (var pen = new Pen(Border)) g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
        if (inset <= 0) return;
        using var inner = new Pen(BorderInner);
        g.DrawRectangle(inner, r.X + inset, r.Y + inset, r.Width - 1 - inset * 2, r.Height - 1 - inset * 2);
    }

    /// <summary>
    /// 見出しの下の飾り罫線。中央に小さな円を置き、線は両端に向かって薄く消える。
    /// </summary>
    public static void DrawOrnamentLine(Graphics g, int left, int right, int y, float scale)
    {
        if (right - left < 20) return;
        var cx = (left + right) / 2f;
        var radius = 3.2f * scale;
        var gap = radius + 4 * scale;

        using (var brush = new LinearGradientBrush(new RectangleF(left, y, right - left, 1), Color.Empty, Color.Empty, 0f))
        {
            brush.InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(0, Line), Line, Line, Color.FromArgb(0, Line)],
                Positions = [0f, 0.3f, 0.7f, 1f],
            };
            g.FillRectangle(brush, left, y, cx - gap - left, 1);
            g.FillRectangle(brush, cx + gap, y, right - cx - gap, 1);
        }

        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Ornament, Math.Max(1f, scale * 0.9f)))
        {
            g.DrawEllipse(pen, cx - radius, y + 0.5f - radius, radius * 2, radius * 2);
        }
        using (var dot = new SolidBrush(Ornament))
        {
            var r = radius * 0.32f;
            g.FillEllipse(dot, cx - r, y + 0.5f - r, r * 2, r * 2);
        }
        g.SmoothingMode = smoothing;
    }

    /// <summary>区切りの点線。</summary>
    public static void DrawDots(Graphics g, int left, int right, int y, float scale)
    {
        using var pen = new Pen(Dots, 1f) { DashPattern = [1f, Math.Max(2f, 2.5f * scale)] };
        g.DrawLine(pen, left, y, right, y);
    }

    /// <summary>四方に尖った星（見出しの飾り）。</summary>
    public static void DrawStar(Graphics g, PointF center, float radius, Color color)
    {
        var inner = radius * 0.3f;
        var points = new PointF[8];
        for (var i = 0; i < 8; i++)
        {
            var r = i % 2 == 0 ? radius : inner;
            var angle = Math.PI / 4 * i - Math.PI / 2;
            points[i] = new PointF(center.X + (float)(Math.Cos(angle) * r), center.Y + (float)(Math.Sin(angle) * r));
        }
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var brush = new SolidBrush(color)) g.FillPolygon(brush, points);
        g.SmoothingMode = smoothing;
    }
}
