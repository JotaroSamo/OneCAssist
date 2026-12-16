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
        return 0;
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
        int listX = margin + Math.Max(0, TextRenderer.MeasureText(codeLine.Replace("\t", "        ").TrimEnd('.'), codeFont, Size.Empty, TextFormatFlags.NoPadding).Width - 40);
        listX = Math.Min(listX, Math.Max(margin, w - popup.Width - doc.Width - 6 - margin));
        if (si != null) using (var b = sig.Snapshot()) g.DrawImage(b, margin + 60, margin);
        using (var b = popup.Snapshot()) g.DrawImage(b, listX, lineY + lineH + 4);
        using (var b = doc.Snapshot()) g.DrawImage(b, listX + popup.Width + 6, lineY + lineH + 4);
        bmp.Save(file, ImageFormat.Png);
    }
}
