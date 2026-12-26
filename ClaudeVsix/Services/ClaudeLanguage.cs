using System;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace ClaudeWorkbench;

internal static class ClaudeLanguage
{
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
