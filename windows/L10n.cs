using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Microsoft.Win32;

// 화면 문구. 두 앱이 strings.json을 함께 쓴다.
static class L10n
{
    const string Key = @"HKEY_CURRENT_USER\Software\MonitorSwitch";

    // 이름은 어느 언어에서든 알아볼 수 있게 그 언어로 적는다.
    public static readonly (string Code, string Name)[] Languages =
        { ("ko", "한국어"), ("en", "English"), ("ja", "日本語"), ("zh-Hans", "简体中文"), ("zh-Hant", "繁體中文"), ("es", "Español"), ("fr", "Français") };

    static readonly Dictionary<string, Dictionary<string, string>> strings = Load();

    public static string Current { get; private set; } = Resolve();

    // 사용자가 고른 언어. 아직 고르지 않았으면 null이고, 그동안은 시스템의 언어로 보여 준다.
    public static string Chosen
    {
        get => Registry.GetValue(Key, "language", null) is string code && Languages.Any(language => language.Code == code) ? code : null;
        set
        {
            Registry.SetValue(Key, "language", value);
            Current = Resolve();
        }
    }

    public static int CurrentIndex => Array.FindIndex(Languages, language => language.Code == Current);

    public static string Tr(string key, params object[] values) => string.Format(strings[key][Current], values);

    // 지원하지 않는 언어의 시스템에서는 영어로 보여 준다.
    static string Resolve()
    {
        if (Chosen is string chosen) return chosen;
        var system = CultureInfo.CurrentUICulture;
        var code = system.TwoLetterISOLanguageName;
        if (code == "zh") return new[] { "Hant", "CHT", "TW", "HK", "MO" }.Any(system.Name.Contains) ? "zh-Hant" : "zh-Hans";
        return Languages.Any(language => language.Code == code) ? code : "en";
    }

    static Dictionary<string, Dictionary<string, string>> Load()
    {
        using (var stream = typeof(L10n).Assembly.GetManifestResourceStream("strings.json"))
        using (var reader = new StreamReader(stream))
            return new JavaScriptSerializer().Deserialize<Dictionary<string, Dictionary<string, string>>>(reader.ReadToEnd());
    }
}
