using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Logging;

namespace Sts2McpTeammate;

/// <summary>
/// Public extensibility hook for third-party compatibility bridge mods.
/// Any external mod can register custom MCP tools or extra observation state contributors
/// at runtime without modifying Sts2McpTeammate.
/// </summary>
public static class McpExtensionRegistry
{
    public sealed record ExtensionTool(
        McpToolDefinition Definition,
        Func<JsonElement, Task<object>> Handler,
        string OwnerModId);

    private static readonly ConcurrentDictionary<string, ExtensionTool> CustomTools = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Func<ulong, object?>> StateContributors = new(StringComparer.Ordinal);

    public static void RegisterTool(
        string ownerModId,
        string toolName,
        string description,
        object inputSchema,
        Func<JsonElement, Task<object>> handler)
    {
        if (string.IsNullOrWhiteSpace(toolName))
            throw new ArgumentException("toolName cannot be empty.", nameof(toolName));
        if (handler == null)
            throw new ArgumentNullException(nameof(handler));

        var def = new McpToolDefinition(toolName.Trim(), description ?? "", inputSchema ?? new { type = "object", properties = new { } });
        CustomTools[def.Name] = new ExtensionTool(def, handler, string.IsNullOrWhiteSpace(ownerModId) ? "external" : ownerModId.Trim());
        Log.Info($"[{ModEntry.ModId}] Registered extension MCP tool '{def.Name}' from '{ownerModId}'.", 0);
    }

    public static void RegisterStateContributor(string key, Func<ulong, object?> contributor)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("key cannot be empty.", nameof(key));
        if (contributor == null)
            throw new ArgumentNullException(nameof(contributor));

        StateContributors[key.Trim()] = contributor;
        Log.Info($"[{ModEntry.ModId}] Registered extension state contributor '{key}'.", 0);
    }

    public static IReadOnlyList<McpToolDefinition> GetExtensionToolDefinitions() =>
        CustomTools.Values.Select(t => t.Definition).OrderBy(d => d.Name, StringComparer.Ordinal).ToList();

    public static bool TryGetTool(string toolName, out ExtensionTool? tool) =>
        CustomTools.TryGetValue(toolName, out tool);

    public static Dictionary<string, object?>? CollectExtraState(ulong peerId)
    {
        if (StateContributors.IsEmpty)
            return null;

        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var kv in StateContributors)
        {
            try
            {
                dict[kv.Key] = kv.Value(peerId);
            }
            catch (Exception ex)
            {
                dict[kv.Key] = new { error = ex.Message };
            }
        }
        return dict.Count > 0 ? dict : null;
    }

    public static object GetSummary() => new
    {
        registered_tools = CustomTools.Values.Select(t => new { name = t.Definition.Name, owner = t.OwnerModId }).ToList(),
        registered_state_contributors = StateContributors.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList()
    };
}
