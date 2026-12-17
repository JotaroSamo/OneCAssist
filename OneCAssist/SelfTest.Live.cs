namespace OneCAssist;

internal static partial class SelfTest
{
    private static void LiveChecks()
    {
        Check(LiveTest.Status(0, 0) == 2, "Live: нет доступных редакторов — пропуск");
        Check(LiveTest.Status(1, 0) == 0 && LiveTest.Status(1, 1) == 1 && LiveTest.Status(0, 1) == 1,
            "Live: ошибка даже одного редактора не скрывается");
        Check(LiveTest.Consistent("А\r\nБ", "А\n", "Б") && LiveTest.Consistent("", "", ""),
            "Live: окончания строк и пустой документ");
        Check(!LiveTest.Consistent("АБ", "Б", "А") && !LiveTest.Consistent("АБ", "", ""),
            "Live: обнаружить несовпадение контекста и текста");
    }
}
