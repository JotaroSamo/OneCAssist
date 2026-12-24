using System;
using System.Windows.Forms;
using OneCAssist.UI;

namespace OneCAssist;

internal sealed partial class Assistant
{
    // Keep the order stable: each position corresponds to Settings.DefaultLetters.
    private static readonly (Command Command, string Title)[] Bindings =
    {
        (Command.Format, "Форматировать"), (Command.Definition, "Перейти к определению"),
        (Command.Usages, "Найти использования"), (Command.Structure, "Структура модуля"),
        (Command.Problems, "Проблемы в модуле"), (Command.Rename, "Переименовать"),
        (Command.DocComment, "Описание метода"), (Command.Search, "Поиск по модулям"),
        (Command.Callers, "Кто вызывает метод"), (Command.Callees, "Что вызывает метод"),
        (Command.Panel, "Боковая панель"),
    };

    private Command? CommandKey(Keys key)
    {
        if (key == Keys.Left) return Command.Back;
        if (key == Keys.Right) return Command.Forward;
        if (key is < Keys.A or > Keys.Z) return null;
        string letters = _settings.CommandLetters;
        int index = letters.IndexOf((char)key);
        if (index >= 0) return Bindings[index].Command;
        if (key == Keys.L && letters[0] == 'F') return Command.Format;
        return null;
    }

    private string Shortcut(int index) => _settings.CommandLetters[index] == '-' ?
        "выключено" : "Ctrl+Alt+" + _settings.CommandLetters[index];

    private void AddCommandKeys(TrayMenu menu, ToolStripItemCollection keys)
    {
        for (int i = 0; i < Bindings.Length; i++)
        {
            int index = i;
            var sub = menu.Sub(keys, () => Bindings[index].Title + "  ·  " + Shortcut(index));
            // Populate on demand. No key capture or input field in the global hook.
            sub.DropDownItems.Add("Выбрать клавишу");
            sub.DropDownOpening += (_, _) =>
            {
                for (int n = sub.DropDownItems.Count - 1; n >= 0; n--) sub.DropDownItems[n].Dispose();
                foreach (char letter in "-ABCDEFGHIJKLMNOPQRSTUVWXYZ")
                {
                    int existing = _settings.CommandLetters.IndexOf(letter);
                    string label = letter == '-' ? "Выключить" : "Ctrl+Alt+" + letter;
                    if (letter != '-' && existing >= 0 && existing != index)
                        label += "  ·  обмен с «" + Bindings[existing].Title + "»";
                    var item = new ToolStripMenuItem(label) { Checked = _settings.CommandLetters[index] == letter };
                    item.Click += (_, _) =>
                    {
                        _settings.CommandLetters = Settings.Rebind(_settings.CommandLetters, index, letter);
                        Changed();
                    };
                    sub.DropDownItems.Add(item);
                }
            };
        }
        menu.Action(keys, "Восстановить сочетания Ctrl+Alt", () => { _settings.CommandLetters = Settings.DefaultLetters; Changed(); });
    }
}
