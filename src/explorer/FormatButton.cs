using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

class FormatButton : Button
{
    readonly PopupColors colors;
    bool hover, pressed;

    internal bool Marked;
    internal float CornerRadius;

    internal FormatButton(PopupColors colors)
    {
        this.colors = colors;
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; base.OnMouseLeave(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = true; base.OnMouseDown(e); Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; base.OnMouseUp(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Color fill = Marked ? colors.Accent : pressed ? colors.Pressed : hover ? colors.Hover : colors.Fill;
        Color edge = Marked ? colors.Accent : hover ? colors.BorderHover : colors.Border;
        e.Graphics.Clear(colors.Background);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float d = 2 * CornerRadius, right = Width - 1 - d, bottom = Height - 1 - d;
        using (var shape = new GraphicsPath())
        using (var brush = new SolidBrush(fill))
        using (var pen = new Pen(edge))
        {
            shape.AddArc(0, 0, d, d, 180, 90);
            shape.AddArc(right, 0, d, d, 270, 90);
            shape.AddArc(right, bottom, d, d, 0, 90);
            shape.AddArc(0, bottom, d, d, 90, 90);
            shape.CloseFigure();
            e.Graphics.FillPath(brush, shape);
            e.Graphics.DrawPath(pen, shape);
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Marked ? colors.OnAccent : colors.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

// The same colors as in ui\Palette.*.xaml, which would need WPF. That would slow down the background program.
class PopupColors
{
    internal Color Background, Text, Fill, Hover, Pressed, Border, BorderHover, Accent, OnAccent;

    internal static PopupColors Current()
    {
        object light = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
        return SystemInformation.HighContrast ? Contrast() : !(light is int) || (int)light != 0 ? Light() : Dark();
    }

    internal static PopupColors Light()
    {
        return Create("#F3F3F3", "#1B1B1B", "#FBFBFB", "#F5F5F5", "#EBEBEB", "#D1D1D1", "#0078D4", "#FFFFFF");
    }

    internal static PopupColors Dark()
    {
        return Create("#202020", "#F2F2F2", "#333333", "#3D3D3D", "#2A2A2A", "#555555", "#4CC2FF", "#000000");
    }

    static PopupColors Contrast()
    {
        Color window = SystemColors.Window;
        return new PopupColors
        {
            Background = window, Fill = window, Hover = window, Pressed = window, Text = SystemColors.WindowText,
            Border = SystemColors.WindowText, BorderHover = SystemColors.Highlight,
            Accent = SystemColors.Highlight, OnAccent = SystemColors.HighlightText
        };
    }

    static PopupColors Create(string background, string text, string fill, string hover, string pressed, string border,
        string accent, string onAccent)
    {
        Func<string, Color> color = ColorTranslator.FromHtml;
        return new PopupColors
        {
            Background = color(background), Text = color(text), Fill = color(fill), Hover = color(hover), Pressed = color(pressed),
            Border = color(border), BorderHover = color(border), Accent = color(accent), OnAccent = color(onAccent)
        };
    }
}
