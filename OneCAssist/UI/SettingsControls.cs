using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace OneCAssist.UI;

// Controls of the settings window. The standard ones draw text with GDI, which looks ragged next to SmoothText.
internal static class SettingsPaint
{
    internal static readonly Color Ink = Color.FromArgb(29, 42, 63), Accent = Color.FromArgb(37, 89, 190),
        Muted = Color.FromArgb(80, 95, 119), Soft = Color.FromArgb(242, 245, 251), Line = Color.FromArgb(178, 188, 207);
    internal const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

    internal static int Px(Control c, int px) => (int)Math.Round(px * c.DeviceDpi / 96.0);

    internal static void Fill(Graphics g, Rectangle r, int radius, Color back, Color? border = null)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using (var path = PopupForm.RoundRect(r, radius))
        {
            if (border is { } line) // two fills: a one-pixel ring without blurred edges
            {
                using var ring = new SolidBrush(line);
                g.FillPath(ring, path);
                using var inner = PopupForm.RoundRect(Rectangle.Inflate(r, -1, -1), Math.Max(1, radius - 1));
                using var fill = new SolidBrush(back);
                g.FillPath(fill, inner);
            }
            else { using var fill = new SolidBrush(back); g.FillPath(fill, path); }
        }
        g.PixelOffsetMode = PixelOffsetMode.Default;
    }

    internal static void Field(Graphics g, Control c)
    {
        g.Clear(c.Parent?.BackColor ?? Color.White);
        Fill(g, c.ClientRectangle, Px(c, 4), Color.White, c.Focused ? Accent : Line);
    }

    internal static void Arrow(Graphics g, Control c, int x, int y, bool up, Color color)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int w = Px(c, 4), h = up ? -Px(c, 2) : Px(c, 2);
        using var pen = new Pen(color, Math.Max(1.4f, c.DeviceDpi / 68f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, new[] { new Point(x - w, y - h), new Point(x, y + h), new Point(x + w, y - h) });
    }
}

internal sealed class TextLabel : Label
{
    protected override void OnPaint(PaintEventArgs e) =>
        SmoothText.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, SettingsPaint.One);
}

internal sealed class TextButton : Button
{
    private bool _hot;
    internal Color Hover = Color.Empty;
    internal TextButton() => SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    protected override void OnMouseEnter(EventArgs e) { _hot = true; base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; base.OnMouseLeave(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? BackColor);
        var back = !_hot ? BackColor : Hover.IsEmpty ? PopupForm.Blend(BackColor, SettingsPaint.Ink, 0.92) : Hover;
        SettingsPaint.Fill(g, ClientRectangle, SettingsPaint.Px(this, 5), back, Focused && ShowFocusCues ? SettingsPaint.Ink : null);
        bool left = TextAlign == ContentAlignment.MiddleLeft;
        var box = left ? Rectangle.FromLTRB(SettingsPaint.Px(this, 14), 0, Width, Height) : ClientRectangle;
        SmoothText.DrawText(g, Text, Font, box, ForeColor, SettingsPaint.One | (left ? 0 : TextFormatFlags.HorizontalCenter));
    }
}

internal sealed class TextCheck : CheckBox
{
    internal TextCheck() => SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? BackColor);
        int s = SettingsPaint.Px(this, 16);
        var box = new Rectangle(1, (Height - s) / 2, s, s);
        bool active = Focused && ShowFocusCues || ClientRectangle.Contains(PointToClient(MousePosition));
        SettingsPaint.Fill(g, box, SettingsPaint.Px(this, 4), Checked ? SettingsPaint.Accent : Color.White,
            Checked ? active ? SettingsPaint.Ink : null : active ? SettingsPaint.Accent : SettingsPaint.Line);
        if (Checked)
        {
            using var pen = new Pen(Color.White, s / 8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            g.DrawLines(pen, new[]
            {
                new PointF(box.X + s * 0.25f, box.Y + s * 0.52f), new PointF(box.X + s * 0.43f, box.Y + s * 0.69f), new PointF(box.X + s * 0.75f, box.Y + s * 0.32f),
            });
        }
        int x = box.Right + SettingsPaint.Px(this, 8);
        SmoothText.DrawText(g, Text, Font, new Rectangle(x, 0, Width - x, Height), ForeColor, SettingsPaint.One);
    }
}

/// <summary>A drop-down list with its own drawing; keyboard, accessibility and the list itself stay native.</summary>
internal sealed class TextCombo : ComboBox
{
    /// <summary>At 96 DPI: Windows Forms does not scale ItemHeight itself.</summary>
    internal int RowHeight = 21;

    internal TextCombo()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        SettingsPaint.Field(e.Graphics, this);
        int pad = SettingsPaint.Px(this, 9), arrow = SettingsPaint.Px(this, 13);
        SmoothText.DrawText(e.Graphics, Text, Font, new Rectangle(pad, 0, Width - pad - arrow - SettingsPaint.Px(this, 7), Height), ForeColor, SettingsPaint.One);
        SettingsPaint.Arrow(e.Graphics, this, Width - arrow, Height / 2, false, SettingsPaint.Muted);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ItemHeight = SettingsPaint.Px(this, RowHeight); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); ItemHeight = SettingsPaint.Px(this, RowHeight); }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if ((e.State & DrawItemState.ComboBoxEdit) != 0) { Invalidate(); return; } // the field itself is drawn by OnPaint
        if (e.Index < 0) return;
        bool on = (e.State & DrawItemState.Selected) != 0;
        using (var back = new SolidBrush(on ? SettingsPaint.Accent : Color.White)) e.Graphics.FillRectangle(back, e.Bounds);
        var box = e.Bounds;
        box.X += SettingsPaint.Px(this, 8);
        box.Width -= SettingsPaint.Px(this, 8);
        SmoothText.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, box, on ? Color.White : ForeColor, SettingsPaint.One);
    }

    protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
}

/// <summary>A number with − and + : click, arrows, wheel, or type the digits.</summary>
internal sealed class Stepper : Control
{
    private readonly decimal _min, _max, _step;
    private decimal _value;
    private string _typed = "";
    private int _wheel;
    internal event EventHandler? ValueChanged;

    internal Stepper(decimal min, decimal max, decimal step, decimal value)
    {
        (_min, _max, _step) = (min, max, step);
        _value = Math.Clamp(value, min, max);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        TabStop = true;
        AccessibleRole = AccessibleRole.SpinButton;
        Text = Shown;
    }

    private string Shown => _value.ToString(_step < 1 ? "0.0" : "0", CultureInfo.GetCultureInfo("ru-RU"));

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal decimal Value
    {
        get => _value;
        set
        {
            value = Math.Clamp(value, _min, _max);
            if (value == _value) return;
            _value = value;
            Text = Shown;
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new Access(this);
    private sealed class Access(Stepper owner) : ControlAccessibleObject(owner)
    {
        public override string? Value { get => owner.Shown; set { if (decimal.TryParse(value, out var v)) owner.Value = v; } }
    }

    private void Step(int by) { _typed = ""; Value += by * _step; }
    private int Button => SettingsPaint.Px(this, 32);

    protected override bool IsInputKey(Keys key) => key is Keys.Up or Keys.Down or Keys.Left or Keys.Right || base.IsInputKey(key);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Up or Keys.Right) Step(1);
        else if (e.KeyCode is Keys.Down or Keys.Left) Step(-1);
        else if (e.KeyCode == Keys.Back) _typed = "";
        base.OnKeyDown(e);
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        char c = e.KeyChar == '.' ? ',' : e.KeyChar;
        if (char.IsAsciiDigit(c) || c == ',' && _step < 1 && _typed.Length > 0 && !_typed.Contains(','))
        {
            _typed += c;
            if (!decimal.TryParse(_typed.TrimEnd(','), NumberStyles.Number, CultureInfo.GetCultureInfo("ru-RU"), out var v) || v > _max)
            {
                _typed = char.IsAsciiDigit(c) ? c.ToString() : "";
                v = _typed.Length > 0 ? c - '0' : _min;
            }
            if (v >= _min) Value = Math.Round(v / _step) * _step; // "1" on the way to "12" is not a value yet
            e.Handled = true;
        }
        base.OnKeyPress(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (e.Button != MouseButtons.Left) { }
        else if (e.X < Button) Step(-1);
        else if (e.X >= Width - Button) Step(1);
        base.OnMouseDown(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _wheel += e.Delta; // a touchpad sends many small parts of one notch
        int steps = _wheel / SystemInformation.MouseWheelScrollDelta;
        _wheel -= steps * SystemInformation.MouseWheelScrollDelta;
        if (steps != 0) Step(steps);
        base.OnMouseWheel(e);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { _typed = ""; base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        SettingsPaint.Field(g, this);
        using (var line = new Pen(SettingsPaint.Soft))
        {
            g.DrawLine(line, Button, 2, Button, Height - 3);
            g.DrawLine(line, Width - Button, 2, Width - Button, Height - 3);
        }
        const TextFormatFlags center = SettingsPaint.One | TextFormatFlags.HorizontalCenter;
        SmoothText.DrawText(g, "−", Font, new Rectangle(0, 0, Button, Height), _value > _min ? SettingsPaint.Ink : SettingsPaint.Line, center);
        SmoothText.DrawText(g, "+", Font, new Rectangle(Width - Button, 0, Button, Height), _value < _max ? SettingsPaint.Ink : SettingsPaint.Line, center);
        SmoothText.DrawText(g, Shown, Font, new Rectangle(Button, 0, Width - 2 * Button, Height), ForeColor, center);
    }
}
