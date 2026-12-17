using System.Linq;
using OneCAssist.UI;

namespace OneCAssist;

internal static partial class SelfTest
{
    private static void Settings18Checks()
    {
        Check(Theme.All.Select(t => t.Name).Distinct().Count() == Theme.All.Count &&
            Theme.All.All(t => Theme.ByName(t.Name) == t && t.Text != t.Back && t.SelText != t.SelBack),
            "настройки: уникальные темы и цвета выделения");
        var settings = new Settings();
        Check(!settings.CheckUpdates && !settings.LineShortcuts && settings.ParameterHints && settings.ExtractShortcuts,
            "настройки: проверка обновлений и сочетания для строк требуют включения");
    }
}
