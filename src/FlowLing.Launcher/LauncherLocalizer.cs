using System.Runtime.InteropServices;
using System.Text;

namespace FlowLing.Launcher;

public static class LauncherLocalizer
{
    public static IReadOnlyList<string> CultureNames { get; } =
    [
        "zh-CN", "zh-TW", "en-US", "es-ES", "pt-BR", "ru-RU",
        "fr-FR", "de-DE", "ja-JP", "ko-KR", "it-IT"
    ];

    private static readonly IReadOnlyDictionary<string, (string AppMissing, string StartFailed)> Strings =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["zh-CN"] = ("无法在以下位置找到 FlowLing 应用：\n{0}\n\n请将 app 文件夹与 FlowLing.exe 放在一起。", "无法启动 FlowLing：\n{0}"),
            ["zh-TW"] = ("在以下位置找不到 FlowLing 應用程式：\n{0}\n\n請將 app 資料夾與 FlowLing.exe 放在一起。", "無法啟動 FlowLing：\n{0}"),
            ["en-US"] = ("Cannot find the FlowLing app at:\n{0}\n\nKeep the app folder next to FlowLing.exe.", "Failed to start FlowLing:\n{0}"),
            ["es-ES"] = ("No se encuentra la aplicación FlowLing en:\n{0}\n\nMantén la carpeta app junto a FlowLing.exe.", "No se pudo iniciar FlowLing:\n{0}"),
            ["pt-BR"] = ("Não foi possível encontrar o aplicativo FlowLing em:\n{0}\n\nMantenha a pasta app ao lado de FlowLing.exe.", "Não foi possível iniciar o FlowLing:\n{0}"),
            ["ru-RU"] = ("Не удалось найти приложение FlowLing по адресу:\n{0}\n\nПапка app должна находиться рядом с FlowLing.exe.", "Не удалось запустить FlowLing:\n{0}"),
            ["fr-FR"] = ("L’application FlowLing est introuvable à l’emplacement :\n{0}\n\nConservez le dossier app à côté de FlowLing.exe.", "Impossible de démarrer FlowLing :\n{0}"),
            ["de-DE"] = ("Die FlowLing-App wurde hier nicht gefunden:\n{0}\n\nDer Ordner app muss sich neben FlowLing.exe befinden.", "FlowLing konnte nicht gestartet werden:\n{0}"),
            ["ja-JP"] = ("次の場所に FlowLing アプリが見つかりません：\n{0}\n\napp フォルダーを FlowLing.exe と同じ場所に置いてください。", "FlowLing を起動できませんでした：\n{0}"),
            ["ko-KR"] = ("다음 위치에서 FlowLing 앱을 찾을 수 없습니다:\n{0}\n\napp 폴더를 FlowLing.exe와 같은 위치에 두세요.", "FlowLing을 시작하지 못했습니다:\n{0}"),
            ["it-IT"] = ("L’app FlowLing non è stata trovata in:\n{0}\n\nMantieni la cartella app accanto a FlowLing.exe.", "Impossibile avviare FlowLing:\n{0}")
        };

    public static string ResolveCulture(string? cultureName)
    {
        if (string.IsNullOrWhiteSpace(cultureName))
            return "en-US";

        var exact = CultureNames.FirstOrDefault(name =>
            name.Equals(cultureName, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact;

        var normalized = cultureName.Trim();
        if (normalized.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-HK", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-MO", StringComparison.OrdinalIgnoreCase))
        {
            return "zh-TW";
        }

        if (normalized.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return "zh-CN";

        var language = normalized.Split('-', '_')[0].ToLowerInvariant();
        return language switch
        {
            "en" => "en-US",
            "es" => "es-ES",
            "pt" => "pt-BR",
            "ru" => "ru-RU",
            "fr" => "fr-FR",
            "de" => "de-DE",
            "ja" => "ja-JP",
            "ko" => "ko-KR",
            "it" => "it-IT",
            _ => "en-US"
        };
    }

    public static string Get(string cultureName, string key)
    {
        var strings = Strings[ResolveCulture(cultureName)];
        return key switch
        {
            "AppMissing" => strings.AppMissing,
            "StartFailed" => strings.StartFailed,
            _ => key
        };
    }

    public static string GetWindowsUiCulture()
    {
        const int localeNameMaxLength = 85;
        var buffer = new StringBuilder(localeNameMaxLength);
        return GetUserDefaultLocaleName(buffer, buffer.Capacity) > 0
            ? buffer.ToString()
            : "en-US";
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetUserDefaultLocaleName(StringBuilder localeName, int localeNameCount);
}
