using System;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OneCAssist;

internal sealed partial class Assistant
{
    private bool _checking;
    private long _nextCheck;
    private static readonly HttpClient Updates = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 256 * 1024 };

    internal static Version? StableTag(string? tag) =>
        tag is { Length: > 1 } && tag[0] == 'v' && Version.TryParse(tag[1..], out var version) &&
        version.Build >= 0 && version.Revision < 0 ? version : null;

    private static void OpenReleases()
    {
        try { Process.Start(new ProcessStartInfo("https://github.com/JotaroSamo/OneCAssist/releases/latest") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("Не удалось открыть страницу версий: " + ex.Message); }
    }

    private void ScheduleUpdateCheck(bool manual = false)
    {
        if (_checking || !manual && (!_settings.CheckUpdates || Environment.TickCount64 < _nextCheck)) return;
        _checking = true;
        _nextCheck = Environment.TickCount64 + 86400000;
        _ = Task.Run(async () =>
        {
            string message;
            bool newer = false;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/JotaroSamo/OneCAssist/releases/latest");
                request.Headers.UserAgent.ParseAdd("OneCAssist/" + Program.Version);
                using var response = await Updates.SendAsync(request);
                response.EnsureSuccessStatusCode();
                using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var latest = StableTag(data.RootElement.GetProperty("tag_name").GetString()) ?? throw new FormatException();
                newer = latest > Version.Parse(Program.Version);
                message = newer ? $"Доступна версия {latest}. В меню трея выберите «Страница релизов»." : "Установлена актуальная версия.";
            }
            catch (Exception ex)
            {
                Log.Debug("Проверка обновлений: " + ex.Message);
                message = "Не удалось проверить обновления. Проверьте подключение к GitHub.";
            }
            PostUi(() =>
            {
                _checking = false;
                if (!_stopping && (manual || newer && _settings.CheckUpdates))
                    _tray.ShowBalloonTip(5000, "OneCAssist", message, ToolTipIcon.Info);
            });
        });
    }
}
