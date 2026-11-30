using LiveSplit.Localization;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace LiveSplit.Linux.UI.Core;

public static class L10n
{
    public static AppLanguage CurrentLanguage => LanguageResolver.ResolveCurrentCultureLanguage();

    public static void ApplyLanguage(string settingValue)
    {
        UiTextCatalog.Initialize(AppContext.BaseDirectory);
        LanguageResolver.SetCurrentLanguageSetting(settingValue);
        CultureInfo culture = LanguageResolver.ResolveCulture(settingValue);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public static string T(string source)
    {
        if (string.IsNullOrEmpty(source)) return source;
        return UiLocalizer.Translate(source, CurrentLanguage);
    }

    public static string TK(string key, string fallback)
        => UiLocalizer.TranslateKey(key, fallback, CurrentLanguage);

    public static IReadOnlyList<AppLanguage> GetSelectableLanguages()
    {
        UiTextCatalog.Initialize(AppContext.BaseDirectory);
        var list = new List<AppLanguage> { AppLanguage.Auto };
        list.AddRange(UiTextCatalog.Languages);
        return list;
    }

    public static string GetLanguageDisplayName(AppLanguage language)
    {
        if (language == null || language.IsAuto)
        {
            return TK(LocalizationKeys.LanguageFollowSystem, "Follow System");
        }
        return language.DisplayName;
    }
}
