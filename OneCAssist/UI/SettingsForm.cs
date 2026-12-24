using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using OneCAssist.Completion;

namespace OneCAssist.UI;

// Explicitly opened from the tray. All edits are staged until the dialog is accepted.
internal sealed class SettingsForm : Form
{
    private static readonly Color Ink = Color.FromArgb(29, 42, 63), Accent = Color.FromArgb(37, 89, 190),
        Muted = Color.FromArgb(80, 95, 119), Soft = Color.FromArgb(242, 245, 251);
    private readonly List<Action> _save = new();
    private readonly List<(Button Tab, Panel Page)> _pages = new();
    private readonly Font _heading = new("Segoe UI", 16, FontStyle.Bold);
    private readonly Font _bold = new("Segoe UI", 10, FontStyle.Bold);
    private readonly Font _body = new("Segoe UI", 10);
    private readonly Panel _rail = new() { BackColor = Color.FromArgb(25, 36, 58) };
    private readonly Settings _s;

    internal SettingsForm(Settings s, string[] titles)
    {
        _s = s;
        SuspendLayout();
        Font = _body;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(800, 548);
        Text = "Настройки OneCAssist";
        BackColor = Color.White;
        ForeColor = Ink;
        ShowIcon = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Place(this, _rail, 0, 0, 200, 548);
        Caption(_rail, "OneCAssist", 22, 21, 166, _heading, Color.White);
        Caption(_rail, "Версия " + Program.Version, 22, 494, 158, _body, Color.LightSteelBlue);
        Appearance();
        Editor();
        KeysPage(titles);
        Integration();
        var footer = Place(this, new Panel { BackColor = Soft }, 200, 480, 600, 68);
        var ok = ActionButton(footer, "Сохранить", 323, 15, 124);
        ok.BackColor = Accent;
        ok.ForeColor = Color.White;
        ok.DialogResult = DialogResult.OK;
        AcceptButton = ok;
        var cancel = ActionButton(footer, "Отмена", 459, 15, 109);
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        ResumeLayout(true);
        SelectPage(0);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { _heading.Dispose(); _bold.Dispose(); _body.Dispose(); }
    }

    internal void Apply() { foreach (var save in _save) save(); }
    internal Bitmap RenderPreview(bool keys)
    {
        SelectPage(keys ? 2 : 0);
        var image = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
        // WM_PRINT skips native edit text when the preview host is off-screen.
        using var graphics = Graphics.FromImage(image);
        using var brush = new SolidBrush(Ink);
        var page = _pages[keys ? 2 : 0].Page;
        foreach (Control box in page.Controls)
        {
            if (box is not (ComboBox or NumericUpDown)) continue;
            var rect = box.Bounds;
            rect.Offset(page.Location);
            rect.Inflate(-3, -3);
            rect.Width -= SystemInformation.VerticalScrollBarWidth;
            graphics.FillRectangle(SystemBrushes.Window, rect);
            graphics.DrawString(box.Text, box.Font, brush, rect.Location);
        }
        return image;
    }

    private static T Place<T>(Control parent, T item, int x, int y, int width, int height) where T : Control
    {
        item.SetBounds(x, y, width, height);
        parent.Controls.Add(item);
        return item;
    }

    private Label Caption(Control parent, string text, int x, int y, int width, Font? font = null, Color? color = null) =>
        Place(parent, new Label { Text = text, Font = font ?? _body, ForeColor = color ?? Ink,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true }, x, y, width, 34);

    private Button ActionButton(Control parent, string text, int x, int y, int width)
    {
        var b = Place(parent, new Button { Text = text, Font = _bold, FlatStyle = FlatStyle.Flat,
            BackColor = Color.White, ForeColor = Ink, Cursor = Cursors.Hand }, x, y, width, 38);
        b.FlatAppearance.BorderSize = 0;
        return b;
    }

    private Panel Page(string name, string detail)
    {
        int index = _pages.Count;
        var tab = ActionButton(_rail, "   " + name, 10, 87 + index * 48, 180);
        tab.TextAlign = ContentAlignment.MiddleLeft;
        tab.FlatAppearance.MouseOverBackColor = Color.FromArgb(49, 74, 120);
        tab.Click += (_, _) => SelectPage(index);
        var page = Place(this, new Panel(), 200, 0, 600, 480);
        Caption(page, name, 28, 17, 540, _heading);
        Caption(page, detail, 29, 51, 550, _body, Muted);
        _pages.Add((tab, page));
        return page;
    }

    private void SelectPage(int selected)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            var (button, page) = _pages[i];
            page.Visible = i == selected;
            button.BackColor = i == selected ? Accent : _rail.BackColor;
            button.ForeColor = i == selected ? Color.White : Color.FromArgb(211, 221, 240);
        }
    }

    private CheckBox Toggle(Control p, int y, string title, bool value, Action<bool> save)
    {
        var check = Place(p, new CheckBox { Text = title, Checked = value, UseVisualStyleBackColor = true },
            34, y, 535, 29);
        _save.Add(() => save(check.Checked));
        return check;
    }

    private void Appearance()
    {
        var p = Page("Внешний вид", "Изменения сразу видны в примере списка подсказок.");
        Caption(p, "Тема", 29, 91, 250, _bold);
        var theme = Place(p, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Тема" }, 33, 128, 242, 28);
        theme.Items.AddRange(Theme.All.Select(t => t.Name).ToArray());
        theme.SelectedItem = Theme.ByName(_s.Theme).Name;
        NumericUpDown Number(string name, int x, decimal value, int min, int max)
        {
            Caption(p, name, x - 4, 91, 138, _bold);
            return Place(p, new NumericUpDown { Minimum = min, Maximum = max, Value = value, AccessibleName = name }, x, 128, 119, 28);
        }
        var size = Number("Шрифт, пт", 300, (decimal)_s.FontSize, 6, 24);
        size.DecimalPlaces = 1;
        size.Increment = 0.5m;
        var rows = Number("Строк в списке", 446, _s.ListRows, 3, 30);
        var footer = Toggle(p, 171, "Подсказка клавиш под списком", _s.ShowFooter, v => _s.ShowFooter = v);
        var preview = Place(p, new Panel { BackColor = Soft }, 33, 222, 532, 228);
        theme.SelectedIndexChanged += (_, _) => preview.Invalidate();
        size.ValueChanged += (_, _) => preview.Invalidate();
        rows.ValueChanged += (_, _) => preview.Invalidate();
        footer.CheckedChanged += (_, _) => preview.Invalidate();
        preview.Paint += (_, e) =>
        {
            using var fonts = new UiFonts((float)size.Value);
            using var popup = new PopupForm { Rows = (int)rows.Value, ShowFooter = footer.Checked, AcceptOnEnter = _s.AcceptOnEnter };
            popup.ApplyStyle(Theme.ByName(theme.Text), fonts);
            var items = new List<Suggestion>();
            foreach (var name in new[] { "Добавить", "Вставить", "Количество", "НайтиСтроки", "Сортировать" })
                items.Add(new Suggestion(new Candidate(name, CandidateKind.TypeMethod), 0, null));
            popup.SetItems(items, 0);
            float scale = Math.Min(1, Math.Min((preview.Width - 20f) / popup.Width, (preview.Height - 20f) / popup.Height));
            using var image = new Bitmap(popup.Width, popup.Height);
            using (var graphics = Graphics.FromImage(image)) popup.Render(graphics, popup.Size);
            int width = (int)(popup.Width * scale), height = (int)(popup.Height * scale);
            e.Graphics.DrawImage(image, (preview.Width - width) / 2, (preview.Height - height) / 2, width, height);
        };
        _save.Add(() => { _s.Theme = theme.Text; _s.FontSize = (float)size.Value; _s.ListRows = (int)rows.Value; });
    }

    private void Editor()
    {
        var p = Page("Редактор", "Автовставка работает при однозначной позиции курсора.");
        Toggle(p, 90, "После точки показывать список OneCAssist", _s.PreferOwnListAfterDot, v => _s.PreferOwnListAfterDot = v);
        Toggle(p, 121, "Показывать описание выбранного варианта", _s.ShowDocs, v => _s.ShowDocs = v);
        Toggle(p, 152, "Показывать сигнатуру при вводе аргументов", _s.ShowSignature, v => _s.ShowSignature = v);
        Toggle(p, 183, "Показывать имена параметров в коде", _s.ParameterHints, v => _s.ParameterHints = v);
        Toggle(p, 214, "Вставлять выбранный вариант по Enter", _s.AcceptOnEnter, v => _s.AcceptOnEnter = v);
        Toggle(p, 245, "Добавлять скобки у методов", _s.InsertParens, v => _s.InsertParens = v);
        Toggle(p, 276, "Разворачивать шаблоны и постфиксы", _s.Snippets, v => _s.Snippets = v);
        Toggle(p, 307, "Предсказывать следующую строку после Enter (Tab вставляет)", _s.PredictNext, v => _s.PredictNext = v);
        Caption(p, "Автовставка", 29, 345, 500, _bold);
        Toggle(p, 378, "Ставить точку с запятой при переходе на новую строку", _s.AutoSemicolon, v => _s.AutoSemicolon = v);
        Toggle(p, 409, "Добавлять парные скобки и кавычки", _s.AutoPairs, v => _s.AutoPairs = v);
        Toggle(p, 440, "Закрывать блоки по Enter", _s.AutoBlocks, v => _s.AutoBlocks = v);
    }

    private void Integration()
    {
        var p = Page("Анализ и данные", "Проверки кода выполняются на этом компьютере.");
        Toggle(p, 93, "Показывать проблему текущей строки", _s.ShowProblemHint, v => _s.ShowProblemHint = v);
        Toggle(p, 127, "Подчёркивать ошибки и предупреждения", _s.UnderlineErrors, v => _s.UnderlineErrors = v);
        Toggle(p, 161, "Показывать тип переменной у курсора", _s.ShowTypeHints, v => _s.ShowTypeHints = v);
        Toggle(p, 195, "Искать неиспользуемые локальные переменные", _s.UnusedLocals, v => _s.UnusedLocals = v);
        Toggle(p, 229, "Читать метаданные из открытой 1С", _s.LiveMetadata, v => _s.LiveMetadata = v);
        Toggle(p, 263, "Исправлять регистр ключевых слов при форматировании", _s.KeywordCase, v => _s.KeywordCase = v);
        Toggle(p, 297, "Выравнивать присваивания при форматировании", _s.AlignAssignments, v => _s.AlignAssignments = v);
        Caption(p, "Обновления", 29, 342, 500, _bold);
        Toggle(p, 380, "Уведомлять о новых версиях OneCAssist", _s.CheckUpdates, v => _s.CheckUpdates = v);
        Caption(p, "Для проверки требуется подключение к GitHub.", 49, 411, 510, _body, Muted);
    }

    private void KeysPage(string[] titles)
    {
        var p = Page("Горячие клавиши", "При выборе занятой буквы команды меняются сочетаниями.");
        string keys = _s.CommandLetters;
        var boxes = new ComboBox[titles.Length];
        void RefreshKeys()
        {
            for (int i = 0; i < boxes.Length; i++)
                boxes[i].SelectedIndex = keys[i] == '-' ? 0 : keys[i] - 'A' + 1;
        }
        for (int i = 0; i < titles.Length; i++)
        {
            int half = (titles.Length + 1) / 2, index = i, x = i < half ? 29 : 305, y = 93 + 195 / half * (i % half);
            Caption(p, titles[i], x, y, 164);
            var combo = Place(p, new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                AccessibleName = titles[i], MaxDropDownItems = 12 }, x + 166, y + 5, 102, 27);
            boxes[i] = combo;
            combo.Items.Add("Выкл.");
            foreach (char letter in "ABCDEFGHIJKLMNOPQRSTUVWXYZ") combo.Items.Add("Ctrl+Alt+" + letter);
            combo.SelectionChangeCommitted += (_, _) =>
            {
                char letter = combo.SelectedIndex == 0 ? '-' : (char)('A' + combo.SelectedIndex - 1);
                keys = Settings.Rebind(keys, index, letter);
                RefreshKeys();
            };
        }
        RefreshKeys();
        _save.Add(() => _s.CommandLetters = keys);
        Toggle(p, 296, "Двойной Shift для поиска методов и объектов", _s.DoubleShiftSearch, v => _s.DoubleShiftSearch = v);
        Toggle(p, 325, "F2 для переименования", _s.RenameOnF2, v => _s.RenameOnF2 = v);
        Toggle(p, 354, "F12 для перехода к определению", _s.DefinitionOnF12, v => _s.DefinitionOnF12 = v);
        Toggle(p, 383, "Дублирование и перемещение строк", _s.LineShortcuts, v => _s.LineShortcuts = v);
        Toggle(p, 412, "Извлечение метода и переменной", _s.ExtractShortcuts, v => _s.ExtractShortcuts = v);
        var reset = ActionButton(p, "Сбросить буквы", 413, 335, 152);
        reset.BringToFront();
        reset.BackColor = Soft;
        reset.Click += (_, _) => { keys = Settings.DefaultLetters; RefreshKeys(); };
    }
}
