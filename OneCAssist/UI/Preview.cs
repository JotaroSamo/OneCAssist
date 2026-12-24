using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using OneCAssist.Completion;
using OneCAssist.Metadata;

namespace OneCAssist.UI;

/// <summary>`--preview [dir]`: renders the list, doc panel and parameter info for every theme into PNGs.</summary>
internal static class Preview
{
    public static int Run(string dir)
    {
        Directory.CreateDirectory(dir);
        Assistant.PreviewSettings(dir);
        var model = new ModuleModel(SelfTest.Module);
        var engine = new CompletionEngine();
        engine.SetModel(model);
        string body = SelfTest.Module[..SelfTest.Module.IndexOf("\t// СуммаКомментарий", StringComparison.Ordinal)];

        foreach (var theme in Theme.All)
        {
            string typed = "Зап";
            var items = engine.Query(body + typed, CodeContext.Parse(body + typed), false);
            var si = engine.Signature(body + "Позиция = СтрНайти(Запрос.Текст, ", false);
            string file = Path.Combine(dir, $"preview-{Array.IndexOf(Theme.All.ToArray(), theme) + 1}.png");
            Render(theme, items, 1, "\tРезультат = " + typed, si, file);
            Console.WriteLine($"{theme.Name}: {file}");
        }
        {
            // compact setup: 7 pt, 6 rows, no key hints
            var items = engine.Query(body + "Зап", CodeContext.Parse(body + "Зап"), false);
            var si = engine.Signature(body + "Позиция = СтрНайти(Запрос.Текст, ", false);
            Render(Theme.All[1], items, 1, "\tРезультат = Зап", si, Path.Combine(dir, "compact-7pt.png"), 7f, 6, false);
        }
        Scenes(dir);
        NavScenes(dir);
        HintScene(dir);
        PanelScene(dir);
        TrayScenes(dir);
        return 0;
    }

    /// <summary>The navigation list: module structure and problems.</summary>
    private static void NavScenes(string dir)
    {
        var theme = Theme.All.First(t => t.Name.Contains("Darcula"));
        var fields = Assistant.QueryPreview();
        RenderNav(theme, fields.Rows, 1, fields.Footer, "ВЫБРАТЬ * ИЗ Справочник.Номенклатура КАК Н",
            Path.Combine(dir, "scene-query-fields.png"), toggle: true);
        var model = new ModuleModel(SelfTest.Module);
        var st = Navigation.Structure(model);
        RenderNav(theme, st, 1, "Структура модуля: 3 метода  ·  Enter — перейти  ·  Esc", "\t// Ctrl+Alt+M", Path.Combine(dir, "scene-structure.png"));
        const string bad = "&НаКлиенте\nПроцедура Записать(Команда)\n\tЗаписатьНаСервер();\n\tСсылка = Справочники.Валюты.ПустаяСсылка();\n\tЕсли Ссылка = Неопределено Тогда;\n\tКонецЕсли\n\tСообщить(1);\nКонецПроцедуры\n\n" +
                           "&НаСервере\nПроцедура ЗаписатьНаСервере()\n\tПерем Лишняя;\n\tЗаписать(Неопределено);\nКонецПроцедуры\n";
        var bm = new ModuleModel(bad);
        var items = Diagnostics.Check(bm).Select(p => new NavItem(p.Line, p.Col, $"{p.Line + 1}: {p.Message}", bm.MethodAt(p.Line)?.Name ?? "",
            p.Severity switch { Severity.Error => CandidateKind.Error, Severity.Warning => CandidateKind.Warning, _ => CandidateKind.Hint })).ToList();
        RenderNav(theme, items, 0, $"Проблемы: {items.Count}  ·  Enter — перейти  ·  Esc", "\t// Ctrl+Alt+E", Path.Combine(dir, "scene-problems.png"));
        var sample = new ModuleModel("Если Код == 1 && Готов Тогда\n    Обновить();;\nКонецЕсли;");
        var plan = QualityChecks.Plan(sample, Diagnostics.Check(sample))!;
        var batch = Assistant.BatchRows(sample, plan);
        batch[1] = batch[1] with { Text = "[ ]" + batch[1].Text[3..] };
        RenderNav(theme, batch, 1, "2/3 · Пробел — выбор · Enter — применить · Esc — отмена",
            "\t// Ctrl+Alt+Shift+E", Path.Combine(dir, "scene-batch.png"));
    }

    /// <summary>A hint above a line of code; the lines before it are drawn above the hint.</summary>
    private static void HintShot(HintForm hint, Theme theme, CandidateKind kind, string message, string fix, string[] code, string dir, string name, int at = 0)
    {
        hint.SetForPreview(kind, message, fix);
        const int margin = 24, row = 22;
        using var codeFont = new Font("Courier New", 10f);
        int codeWidth = code.Max(l => TextRenderer.MeasureText(l, codeFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width);
        int top = margin + at * row;
        using var bmp = new Bitmap(Math.Max(hint.Width, codeWidth) + 2 * margin, top + hint.Height + (code.Length - at) * row + margin, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(PopupForm.Blend(theme.Back, Color.Black, 0.8));
        using (var b = hint.Snapshot()) g.DrawImage(b, margin, top);
        for (int i = 0; i < code.Length; i++)
            TextRenderer.DrawText(g, code[i], codeFont, new Point(margin, i < at ? margin + i * row : top + hint.Height + 6 + (i - at) * row), Color.Gainsboro, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        string file = Path.Combine(dir, name + ".png");
        bmp.Save(file, ImageFormat.Png);
        Console.WriteLine($"{name}: {file}");
    }

    /// <summary>The problem of the caret line with its quick fix, and the rename input.</summary>
    private static void HintScene(string dir)
    {
        var theme = Theme.All.First(t => t.Name.Contains("Darcula"));
        using var fonts = new UiFonts(10f);
        using var hint = new HintForm();
        hint.ApplyStyle(theme, fonts);
        HintShot(hint, theme, CandidateKind.Hint, "Метод «ЗаписатьНаСервере» не объявлен в модуле", "Alt+Enter — Создать процедуру &НаСервере ЗаписатьНаСервере()",
            new[] { "    ЗаписатьНаСервере();" }, dir, "scene-hint");
        string[] code = { "&НаСервере", "Процедура ПоказатьКарточку()", "    ОткрытьФорму(\"Справочник.Номенклатура.ФормаОбъекта\");", "КонецПроцедуры" };
        var problem = Diagnostics.Check(new ModuleModel(string.Join("\n", code))).First(p => p.Line == 2 && p.Severity == Severity.Error);
        HintShot(hint, theme, CandidateKind.Error, problem.Message, "", code, dir, "scene-sides", 2);

        using (var ghost = new GhostForm())
        using (var codeFont = new Font("Courier New", 10f))
        using (var bmp = new Bitmap(760, 96, PixelFormat.Format24bppRgb))
        using (var g = Graphics.FromImage(bmp))
        {
            ghost.ApplyStyle(theme, fonts);
            ghost.Set("Пока Выборка.Следующий() Цикл …", 0.86);
            var size = ghost.Measure(20);
            g.Clear(PopupForm.Blend(theme.Back, Color.Black, 0.8));
            TextRenderer.DrawText(g, "    Выборка = Запрос.Выполнить().Выбрать();", codeFont, new Point(16, 20), Color.Gainsboro, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "    |", codeFont, new Point(16, 44), Color.Gainsboro, TextFormatFlags.NoPadding);
            using var shot = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
            using (var sg = Graphics.FromImage(shot)) ghost.Render(sg, size);
            g.DrawImage(shot, 64, 42);
            string file = Path.Combine(dir, "scene-predict.png");
            bmp.Save(file, ImageFormat.Png);
            Console.WriteLine($"scene-predict: {file}");
        }

        var rename = new System.Collections.Generic.List<NavItem> { new(0, 0, "ИтогоПоДокументу", "4 места в методе Записать", CandidateKind.Local) };
        RenderNav(theme, rename, 0, "Новое имя для «Сумма»  ·  Enter — просмотр  ·  Esc", "	Сумма = Сумма + Строка.Сумма; // Ctrl+Alt+R",
            Path.Combine(dir, "scene-rename.png"));
        RenderNav(theme, new()
        {
            new(1, 0, "[=] 2:2  Сумма → Итог = 0;", "объявление", CandidateKind.Local),
            new(3, 0, "[x] 4:2  Сумма → Итог = Сумма + Строка.Сумма;", "", CandidateKind.Local),
            new(3, 0, "[x] 4:10  Сумма = Сумма → Итог + Строка.Сумма;", "", CandidateKind.Local),
            new(6, 0, "[ ] 7:11  Сообщить(Сумма → Итог);", "", CandidateKind.Local),
        }, 1, "3/4 · Пробел — выбор · Enter — применить · Esc — отмена", "\tСумма = Сумма + Строка.Сумма;",
            Path.Combine(dir, "scene-rename-preview.png"));
    }

    private static void RenderNav(Theme theme, System.Collections.Generic.List<NavItem> nav, int selected, string footer, string codeLine, string file, bool toggle = false)
    {
        using var fonts = new UiFonts(10f);
        using var popup = new PopupForm { Rows = 12, FooterText = footer, ToggleOnClick = toggle };
        popup.ApplyStyle(theme, fonts);
        popup.SetItems(nav.Select(n => new Suggestion(new Candidate(n.Text, n.Kind) { Detail = n.Detail }, 0, null)).ToList(), selected);
        const int margin = 24;
        using var codeFont = new Font("Courier New", 10f);
        using var bmp = new Bitmap(popup.Width + 2 * margin, popup.Height + 2 * margin + 24, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        var editorBack = PopupForm.Luma(theme.Back) < 0.5 ? PopupForm.Blend(theme.Back, Color.Black, 0.8) : Color.White;
        g.Clear(editorBack);
        TextRenderer.DrawText(g, codeLine, codeFont, new Point(margin, margin), PopupForm.Luma(editorBack) < 0.5 ? Color.Gainsboro : Color.Black,
            TextFormatFlags.NoPadding | TextFormatFlags.ExpandTabs);
        using (var b = popup.Snapshot()) g.DrawImage(b, margin, margin + 24);
        bmp.Save(file, ImageFormat.Png);
        Console.WriteLine($"{Path.GetFileNameWithoutExtension(file)}: {file}");
    }

    /// <summary>The side panel: both tabs and the collapsed strip, in every theme.</summary>
    private static void PanelScene(string dir)
    {
        var model = new ModuleModel(SelfTest.PanelModule);
        var data = new PanelData(default, PanelModel.Methods(model), PanelModel.Problems(model, Diagnostics.Check(model, null, true)));
        using var fonts = new UiFonts(10f);
        for (int n = 0; n < Theme.All.Count; n++)
        {
            using var panel = new PanelForm();
            panel.ApplyStyle(Theme.All[n], fonts);
            panel.SetData(data, data.Methods[1].Line + 1);
            const int height = 560, gap = 24;
            using var bmp = new Bitmap(2 * 352 + 45 + 4 * gap, height + 2 * gap, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(PopupForm.Luma(Theme.All[n].Back) < 0.5 ? PopupForm.Blend(Theme.All[n].Back, Color.Black, 0.6) : Color.FromArgb(225, 228, 234));
            int x = gap;
            foreach (var (collapsed, problems) in new[] { (false, false), (false, true), (true, false) })
            {
                panel.Configure(collapsed, problems);
                panel.Size = new Size(panel.WantedWidth, height);
                using var b = panel.Snapshot();
                g.DrawImage(b, x, gap);
                x += b.Width + gap;
            }
            string file = Path.Combine(dir, $"panel-{n + 1}.png");
            bmp.Save(file, ImageFormat.Png);
            Console.WriteLine($"panel {Theme.All[n].Name}: {file}");
        }
    }

    /// <summary>The tray menu with one submenu open, in a dark and a light theme.</summary>
    private static void TrayScenes(string dir)
    {
        foreach (var theme in new[] { Theme.All.First(t => t.Name.Contains("Darcula")), Theme.All.First(t => t.Name.Contains("Rider Light")) })
        {
            using var m = new TrayMenu();
            bool on = true;
            m.Header("OneCAssist " + Program.Version, () => "● Активен · проблем в модуле: 2");
            var root = m.Strip.Items;
            m.Toggle(root, "Подсказки включены", () => on, _ => { }, "двойной клик");
            m.Action(root, "Настройки…", () => { });
            m.Action(root, "Проверить обновления", () => { });
            m.Action(root, "Страница релизов", () => { });
            m.Separator(root);
            m.Sub(root, "Внешний вид");
            var compl = m.Sub(root, "Автодополнение");
            m.Sub(root, "Автовставка");
            m.Sub(root, "Форматирование кода");
            m.Sub(root, "Метаданные конфигурации");
            m.Sub(root, "Горячие клавиши");
            m.Separator(root);
            m.Toggle(root, "Запускать вместе с Windows", () => false, _ => { });
            m.Action(root, "Открыть лог", () => { });
            m.Action(root, "Выход", () => { });
            var c = compl.DropDownItems;
            m.Toggle(c, "После точки показывать список OneCAssist", () => true, _ => { });
            m.Toggle(c, "Панель описания", () => true, _ => { }, "Ctrl+Q");
            m.Toggle(c, "Подсказка параметров при вводе «(»", () => true, _ => { });
            m.Toggle(c, "Enter тоже вставляет", () => true, _ => { });
            m.Toggle(c, "Скобки у методов", () => false, _ => { });
            m.Separator(c);
            m.Toggle(c, "Шаблоны и постфиксы (Если…, Массив.дк)", () => true, _ => { }, "Tab");
            m.Action(c, "Свои шаблоны… (открыть файл)", () => { });
            m.Separator(c);
            m.Toggle(c, "Проблема строки над курсором", () => true, _ => { }, "Alt+Enter");
            m.Toggle(c, "Подчёркивать ошибку текущей строки", () => true, _ => { });
            m.Toggle(c, "Тип переменной у курсора", () => true, _ => { });
            m.Toggle(c, "Неиспользуемые локальные переменные", () => true, _ => { });
            m.ApplyTheme(theme);
            compl.Select();

            using var a = Snap(m.Strip);
            using var b = Snap(compl.DropDown);
            int y = compl.Bounds.Top;
            using var bmp = new Bitmap(a.Width + b.Width + 48, Math.Max(a.Height, y + b.Height) + 48, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(PopupForm.Luma(theme.Back) < 0.5 ? Color.FromArgb(32, 32, 36) : Color.FromArgb(225, 228, 234));
            g.DrawImage(a, 24, 24);
            g.DrawImage(b, 24 + a.Width - 4, 24 + y);
            string file = Path.Combine(dir, $"tray-menu-{(PopupForm.Luma(theme.Back) < 0.5 ? "dark" : "light")}.png");
            bmp.Save(file, ImageFormat.Png);
            Console.WriteLine($"tray: {file}");
        }
    }

    private static Bitmap Snap(ToolStrip s)
    {
        s.PerformLayout();
        var size = s.GetPreferredSize(Size.Empty);
        s.Size = size;
        var bmp = new Bitmap(size.Width, size.Height);
        s.DrawToBitmap(bmp, new Rectangle(Point.Empty, size));
        return bmp;
    }

    /// <summary>Feature screenshots for the README (Darcula), built on the sample configuration dump.</summary>
    private static void Scenes(string dir)
    {
        string md = Path.Combine(Path.GetTempPath(), "OneCAssist-pv-" + Guid.NewGuid().ToString("N"));
        try
        {
            SampleDump.WriteTo(md);
            var cfg = ConfigMetadata.Load(md)!;
            var e = new CompletionEngine();
            e.SetMetadata(new MetadataIndex(cfg));
            var theme = Theme.All.First(t => t.Name.Contains("Darcula"));
            const string plain = "Процедура Тест()\n\tА = 1;\n";
            e.SetModel(new ModuleModel(plain + "КонецПроцедуры\n"));

            void Scene(string name, string before, string codeLine, int selected, string? sigBefore = null)
            {
                var items = e.Query(before, CodeContext.Parse(before), false);
                if (items.Count == 0) { Console.WriteLine($"{name}: пусто"); return; }
                var si = sigBefore != null ? e.Signature(sigBefore, false) : null;
                string file = Path.Combine(dir, $"scene-{name}.png");
                Render(theme, items, Math.Min(selected, items.Count - 1), codeLine, si, file);
                Console.WriteLine($"{name}: {file}");
            }

            Scene("metadata", plain + "\tТовар = Справочники.Номенклатура.НайтиПоКоду(\"001\").",
                "\tТовар = Справочники.Номенклатура.НайтиПоКоду(\"001\").", 0);
            Scene("common", plain + "\tАртикул = ОбщегоНазначенияСервер.Зна", "\tАртикул = ОбщегоНазначенияСервер.Зна", 0,
                plain + "\tАртикул = ОбщегоНазначенияСервер.ЗначениеРеквизитаОбъекта(Ссылка, ");
            string q = plain + "\tЗапрос.Текст = \"ВЫБРАТЬ\n\t|\tТ.Ссылка\n\t|ИЗ\n\t|\tСправочник.Номенклатура КАК Т\n\t|\tЛЕВОЕ СОЕДИНЕНИЕ РегистрНакопления.ОстаткиТоваров.Остатки(&Дата) КАК О\n\t|\tПО О.Номенклатура = Т.Ссылка\n\t|ГДЕ О.";
            Scene("query", q, "\t|ГДЕ О.", 0);
            Scene("snippet", plain + "\tПопыт", "\tПопыт", 0);

            var nom = cfg.Find(MdKind.Catalog, "Номенклатура")!;
            string form = File.ReadAllText(nom.Forms.First(f => f.ModulePath != null).ModulePath!).Replace("\r\n", "\n") + "\n&НаКлиенте\nПроцедура Новая()\n";
            e.SetModel(new ModuleModel(form + "КонецПроцедуры\n"));
            Scene("form", form + "\tЭлементы.ДополнительныеРеквизиты.ТекущиеДанные.", "\tЭлементы.ДополнительныеРеквизиты.ТекущиеДанные.", 0);
        }
        finally
        {
            TypeRegistry.Dynamic = null;
            try { Directory.Delete(md, true); } catch { }
        }
    }

    private static void Render(Theme theme, System.Collections.Generic.List<Suggestion> items, int selected, string codeLine, SignatureInfo? si, string file,
        float fontSize = 10f, int rows = 10, bool footer = true)
    {
        using var fonts = new UiFonts(fontSize);
        using var popup = new PopupForm();
        using var doc = new DocForm();
        using var sig = new SignatureForm();
        popup.Rows = rows;
        popup.ShowFooter = footer;
        popup.ApplyStyle(theme, fonts);
        doc.ApplyStyle(theme, fonts);
        sig.ApplyStyle(theme, fonts);
        popup.SetItems(items, selected);
        doc.SetForPreview(items[Math.Min(selected, items.Count - 1)].Doc ?? new DocInfo { Title = "—" });
        if (si != null) sig.SetForPreview(si);

        const int margin = 24, lineH = 20;
        int sigH = si != null ? sig.Height + 8 : 0;
        using var codeFont = new Font("Courier New", 10f);
        int codeW = TextRenderer.MeasureText(codeLine.Replace("\t", "    "), codeFont).Width;
        int w = Math.Max(margin + popup.Width + 6 + doc.Width + margin, Math.Max(codeW, sig.Width) + 2 * margin + 60);
        int h = margin + sigH + lineH + 4 + Math.Max(popup.Height, doc.Height) + margin;
        using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        var editorBack = PopupForm.Luma(theme.Back) < 0.5 ? PopupForm.Blend(theme.Back, Color.Black, 0.8) : Color.White;
        g.Clear(editorBack);

        int lineY = margin + sigH;
        var codeColor = PopupForm.Luma(editorBack) < 0.5 ? Color.Gainsboro : Color.Black;
        TextRenderer.DrawText(g, codeLine, codeFont, new Point(margin, lineY), codeColor, TextFormatFlags.NoPadding | TextFormatFlags.ExpandTabs);
        int listX = margin + Math.Max(0, TextRenderer.MeasureText(codeLine.Replace("\t", "        ").TrimEnd('.'), codeFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width - 40);
        listX = Math.Min(listX, Math.Max(margin, w - popup.Width - doc.Width - 6 - margin));
        if (si != null) using (var b = sig.Snapshot()) g.DrawImage(b, margin + 60, margin);
        using (var b = popup.Snapshot()) g.DrawImage(b, listX, lineY + lineH + 4);
        using (var b = doc.Snapshot()) g.DrawImage(b, listX + popup.Width + 6, lineY + lineH + 4);
        bmp.Save(file, ImageFormat.Png);
    }
}
