using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ClaudeWorkbench;

internal static class ClaudeLanguage
{
    private static readonly JObject Catalog = LoadCatalog();
#if NET11_0_OR_GREATER
    private static readonly System.Threading.AsyncLocal<string?> Language = new();
    private static string? _selected { get => Language.Value; set => Language.Value = value; }
#else
    private static string? _selected;
#endif

    internal static string? Selected
    {
        get => _selected;
        set => _selected = Normalize(value);
    }

    private static JObject LoadCatalog()
    {
        using var resource = typeof(ClaudeLanguage).Assembly.GetManifestResourceStream("ClaudeWorkbench.Strings.json")
            ?? throw new InvalidDataException("ClaudeWorkbench.Strings.json");
        using var reader = new StreamReader(resource);
        return JObject.Parse(reader.ReadToEnd());
    }

    internal static JObject Strings(string locale)
    {
        var index = Catalog["locales"]!.Values<string>().ToList().IndexOf(Resolve(locale));
        return new JObject(Catalog.Properties().Where(p => p.Name != "locales")
            .Select(p => new JProperty(p.Name, p.Value[index])));
    }

    internal static string T(string key, params object[] values)
    {
        var locale = Resolve(Selected);
        var index = Catalog["locales"]!.Values<string>().ToList().IndexOf(locale);
        var text = (string)Catalog[key]![index]!;
        return values.Length == 0 ? text : string.Format(CultureInfo.GetCultureInfo(locale), text, values);
    }

    internal static string? Normalize(string? value)
    {
        var language = value?.Trim().Split('-', '_')[0].ToLowerInvariant();
        return language switch
        {
            "de" => "de-DE",
            "es" => "es-ES",
            "fr" => "fr-FR",
            "pt" => "pt-BR",
            "en" => "en-US",
            _ => null
        };
    }

    internal static string Resolve(string? value)
        => Normalize(value) ?? Normalize(CultureInfo.CurrentUICulture.Name) ?? "en-US";

    internal static string? Preference(JObject state)
        => Normalize((string?)state["language"] ?? (string?)state["localeOverride"] ?? (string?)state["chatgpt.localeOverride"]);
}
