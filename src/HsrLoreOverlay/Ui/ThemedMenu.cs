namespace HsrLoreOverlay.Ui;

/// <summary>
/// メニュー（≡ と通知領域のアイコン）の見た目。薄い黒の地に細い金の枠、選んでいる行は左端に金の線。
/// 項目の文字色を Theme.Warning にすると、注意が必要な項目（終了など）として描く。
/// </summary>
internal static class ThemedMenu
{
    private static readonly ToolStripRenderer Renderer = new MenuRenderer();
    private static readonly Font MenuFont = new(Theme.FontFamily, 10f);

    /// <summary>メニューと、その中の子メニューに見た目を当てる。項目を追加し終えてから呼ぶ。</summary>
    public static void Apply(ToolStripDropDown menu)
    {
        menu.Renderer = Renderer;
        menu.BackColor = Theme.Back;
        menu.ForeColor = Theme.Text;
        menu.Font = MenuFont;
        var pad = (int)Math.Round(4 * menu.DeviceDpi / 96f);
        menu.Padding = new Padding(1, pad, 1, pad);
        foreach (var item in menu.Items.OfType<ToolStripMenuItem>())
        {
            item.Padding = new Padding(0, pad / 2, 0, pad / 2);
            if (item.HasDropDownItems) Apply(item.DropDown);
        }
    }

    private sealed class MenuRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(Theme.Back);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            Theme.DrawFrame(e.Graphics, new Rectangle(Point.Empty, e.ToolStrip.Size), 0);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // チェック用の余白も地と同じ色のまま
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var scale = e.ToolStrip?.DeviceDpi / 96f ?? 1f;
            var rect = new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height);
            using (var brush = new SolidBrush(Theme.Hover)) e.Graphics.FillRectangle(brush, rect);
            using var bar = new SolidBrush(IsWarning(e.Item) ? Theme.Warning : Theme.Gold);
            e.Graphics.FillRectangle(bar, rect.X, rect.Y, Math.Max(2, (int)Math.Round(2 * scale)), rect.Height);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? Theme.SubText
                        : IsWarning(e.Item) ? Theme.Warning
                        : e.Item.ForeColor.ToArgb() == Theme.Gold.ToArgb() ? Theme.Gold // 知らせたい項目（アプリの新しい版）
                        : e.Item.Selected ? Theme.TextBright
                        : Theme.Text;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            var scale = e.ToolStrip?.DeviceDpi / 96f ?? 1f;
            var margin = (int)Math.Round(10 * scale);
            Theme.DrawDots(e.Graphics, margin, e.Item.Width - margin, e.Item.Height / 2, scale);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Selected == true ? Theme.Gold : Theme.SubText;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            // ✓ を線で描く（画像やフォントに頼らない）
            var r = e.ImageRectangle;
            var s = Math.Min(r.Width, r.Height) * 0.6f;
            var x = r.X + (r.Width - s) / 2f;
            var y = r.Y + (r.Height - s) / 2f;
            var g = e.Graphics;
            var smoothing = g.SmoothingMode;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var pen = new Pen(Theme.Gold, Math.Max(1.5f, s / 8f));
            g.DrawLines(pen, [new PointF(x, y + s * 0.55f), new PointF(x + s * 0.38f, y + s * 0.9f), new PointF(x + s, y + s * 0.12f)]);
            g.SmoothingMode = smoothing;
        }

        private static bool IsWarning(ToolStripItem item) => item.ForeColor.ToArgb() == Theme.Warning.ToArgb();
    }
}
