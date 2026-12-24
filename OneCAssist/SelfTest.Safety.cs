namespace OneCAssist;

internal static partial class SelfTest
{
    private static void SafetyChecks()
    {
        string keys = UI.Settings.DefaultLetters;
        Check(UI.Settings.ValidLetters("F") == keys && UI.Settings.ValidLetters("FFFFFFFFFF") == keys &&
              UI.Settings.Rebind(keys, 0, 'B') == "BFUMERDGHJP" &&
              UI.Settings.ValidLetters(UI.Settings.Rebind(keys, 2, '-')) == "FB-MERDGHJP",
              "сочетания: обмен, отключение и восстановление после ошибки настроек");
        Check(Assistant.IsSemicolonInsertion(1, 5, 1, 5, "", ";") &&
              !Assistant.IsSemicolonInsertion(1, 5, 1, 6, " ", ";") &&
              !Assistant.IsSemicolonInsertion(1, 5, 2, 5, "", ";") &&
              !Assistant.IsSemicolonInsertion(1, 5, 1, 5, "", ";;"),
              "Alt+Enter: прямой ввод только для одиночной точки с запятой");
        Check(Assistant.SemicolonApplied("А\nБ", "А\nБ;", 3) &&
              Assistant.SemicolonApplied("А // Б", "А; // Б", 1) &&
              !Assistant.SemicolonApplied("А\nБ", "А;\nБ", 3) &&
              !Assistant.SemicolonApplied("А", "А;;", 1) &&
              !Assistant.SemicolonApplied("А // Б", "А; // В", 1) &&
              !Assistant.SemicolonApplied("А", "А;", -1),
              "Alt+Enter: проверка позиции «;» и сохранности остального текста");
        Check(Assistant.RefreshDelay(true, 0) == 0 && Assistant.RefreshDelay(false, 0) == 16 &&
              Assistant.RefreshDelay(false, 10) == 6 && Assistant.RefreshDelay(false, 40) == 0,
              "подсказки: задержка учитывает время, уже затраченное на работу");
        var caret = new System.Drawing.Rectangle(2152, 853, 1, 16);
        Check(NativeCompletion.IsListStyle(0x96080000u) && !NativeCompletion.IsListStyle(0x96C80000u) &&
              !NativeCompletion.IsListStyle(0x56080000u) && !NativeCompletion.IsListStyle(0),
              "список 1С: пропуск окон с заголовком, дочерних окон и неизвестного стиля");
        var below = new System.Drawing.Rectangle(2152, 869, 260, 192);
        var above = new System.Drawing.Rectangle(2152, 661, 260, 192);
        Check(NativeCompletion.Matches(below, caret, "Таблица.", true) &&
              NativeCompletion.Matches(above, caret, "Объект.Строка.", true), "список 1С: над и под кареткой");
        Check(!NativeCompletion.Matches(below, caret, "// Таблица.", true) &&
              !NativeCompletion.Matches(below, caret, "А = \"Таблица.", true) &&
              !NativeCompletion.Matches(below, caret, "Таблица", true), "список 1С: пропуск строк, комментариев и ввода без точки");
        var old = new Completion.ModuleModel("Процедура А()\n\tБ = 1;\n\tВ\nКонецПроцедуры");
        Check(old.HasLinesBefore("Процедура А()\n\tБ = 1;\n\tВв", true) &&
              !old.HasLinesBefore("Процедура А()\n\tТовар = 1;\n\tТ", true) &&
              !old.HasLinesBefore("\tТовар = 1;\n\tТ", false), "устаревший текст модуля виден и в его начале");
        var typed = new System.Drawing.Rectangle(caret.X + 24, caret.Y, caret.Width, caret.Height);
        Check(NativeCompletion.Matches(below, typed, "Таблица.Кол", true, 8) &&
              !NativeCompletion.Matches(below, typed, "Таблица.Кол", true) &&
              !NativeCompletion.Matches(below, typed, "Таблица.", true, 8), "список 1С: буквы после точки");
        Check(!NativeCompletion.Matches(below, caret, "Таблица.", false) &&
              !NativeCompletion.Matches(below, System.Drawing.Rectangle.Empty, "Таблица.", true) &&
              !NativeCompletion.Matches(new System.Drawing.Rectangle(40, 100, 200, 200), caret, "Таблица.", true),
              "список 1С: не трогать чужие окна и выделение");
        var source = new DocumentId(17, "3.4.5");
        Check(source.Matches(new DocumentId(17, "3.4.5")), "UIA: тот же документ");
        Check(!source.Matches(new DocumentId(17, "3.4.6")), "UIA: смена модуля в том же процессе");
        Check(!source.Matches(new DocumentId(18, "3.4.5")), "UIA: смена процесса");
        Check(!default(DocumentId).Matches(default), "UIA: неизвестный документ");
        var original = new Completion.ModuleModel("Процедура Чужая()\nКонецПроцедуры");
        var blank = Assistant.ModelFor(original, source, new DocumentId(17, "3.4.6"), "");
        Check(blank.Methods.Count == 0 && blank.Text.Length == 0, "UIA: пустой модуль не наследует чужие методы");
        Check(Assistant.ModelFor(original, source, source, "").Methods.Count == 0, "UIA: удаление всего текста модуля");
        Check(ReferenceEquals(original, Assistant.ModelFor(original, source, source, original.Text)),
            "UIA: неизменившийся модуль использует прежнюю модель");
        Check(Assistant.MayReplay(source, source, 8, 8, true), "Ввод: повтор в том же редакторе и позиции");
        Check(!Assistant.MayReplay(source, source, 8, 9, true), "Ввод: отмена повтора после клика или сочетания клавиш");
        Check(!Assistant.MayReplay(source, source, 8, 8, false), "Ввод: не заменять выделение после ошибки вставки");
        Check(!Assistant.MayReplay(source, new DocumentId(17, "3.4.6"), 8, 8, true), "Ввод: не повторять в другом модуле");
        Check(EditorReader.NormOffset("А\nА", 1, 0) == 2 && EditorReader.NormOffset("А\nА", 2, 0) == -1,
            "Вставка: различать одинаковые блоки и отсутствующую строку");
        Check(ClipboardSwap.Owns(20, 20) && !ClipboardSwap.Owns(20, 21) && !ClipboardSwap.Owns(0, 0),
            "Буфер обмена: восстанавливать только при совпадении версии");
        Check(Assistant.CanBuffer(false, false, false) && !Assistant.CanBuffer(true, false, false)
            && !Assistant.CanBuffer(false, true, false) && !Assistant.CanBuffer(false, false, true),
            "Шаблон: пропускать сочетания с Ctrl, Alt и Win");
    }
}
