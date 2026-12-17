using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using OneCAssist.UI;

namespace OneCAssist;

internal sealed partial class Assistant
{
    private static string[] CommandTitles() => Bindings.Select(binding => binding.Title).ToArray();

    private void OpenSettings()
    {
        HideAll();
        using var form = new SettingsForm(_settings, CommandTitles());
        if (form.ShowDialog() != DialogResult.OK) return;
        form.Apply();
        Changed();
    }

    internal static void PreviewSettings(string dir)
    {
        using var host = new Panel();
        using var form = new SettingsForm(new Settings { Theme = Theme.All[^1].Name }, CommandTitles())
            { TopLevel = false, FormBorderStyle = FormBorderStyle.None };
        host.Controls.Add(form);
        host.CreateControl();
        form.Show();
        foreach (bool keys in new[] { false, true })
        {
            using var image = form.RenderPreview(keys);
            image.Save(Path.Combine(dir, keys ? "settings-keys.png" : "settings.png"), ImageFormat.Png);
        }
    }
}
