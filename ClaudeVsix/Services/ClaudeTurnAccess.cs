using Newtonsoft.Json.Linq;

namespace ClaudeWorkbench;

internal static class ClaudeTurnAccess
{
    internal static bool IsPlan(JObject args, JObject settings)
        => (string?)args["collaborationMode"]?["mode"] == "plan" || (string?)settings["claude-permission"] == "plan";

    internal static bool RequestsFullAccess(JObject args, JObject settings)
        => (string?)args["sandboxPolicy"]?["type"] == "dangerFullAccess" && !IsPlan(args, settings);

    internal static bool CanEdit(JObject args, JObject settings)
        => !IsPlan(args, settings) && (string?)args["sandboxPolicy"]?["type"] != "readOnly"
            && ((string?)settings["claude-permission"] == "edit" || RequestsFullAccess(args, settings));
}
