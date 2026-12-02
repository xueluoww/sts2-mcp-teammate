using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Logging;

namespace Sts2McpTeammate;

public sealed record McpConnectionSnapshot(
    bool IsRunning,
    int ActiveSessions,
    string? PrimarySessionShortId,
    bool IsWaitingForChange,
    string? CurrentTool,
    DateTimeOffset? LastActivityUtc,
    long TotalToolCalls)
{
    public bool IsRecentlyActive =>
        IsRunning && (IsWaitingForChange || !string.IsNullOrEmpty(CurrentTool) ||
        (LastActivityUtc.HasValue && (DateTimeOffset.UtcNow - LastActivityUtc.Value).TotalSeconds < 120));
}

/// <summary>
/// Native in-process MCP Streamable HTTP (spec 2025-03-26) server running directly inside STS2.
/// Supports primary controller session locking to prevent multiple Antigravity conversations from
/// competing over chat messages or duplicate actions.
/// </summary>
public sealed class McpHttpServer : IDisposable
{
    public const string ProtocolVersion = "2025-03-26";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    private readonly string _host;
    private readonly int _port;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sessions = new();
    private readonly object _sessionLock = new();
    private string? _primarySessionId;
    private Task? _acceptLoop;
    private volatile bool _isRunning;
    private int _waitingForChangeCount;
    private volatile string? _currentTool;
    private long _lastActivityTicks;
    private long _totalToolCalls;

    public bool IsRunning => _isRunning;

    public string? PrimarySessionId
    {
        get { lock (_sessionLock) return _primarySessionId; }
    }

    public static string? FormatShortSessionId(string? sid) =>
        string.IsNullOrEmpty(sid) ? null : "#" + (sid.Length >= 6 ? sid.Substring(0, 6) : sid);

    public McpHttpServer(string host, int port)
    {
        _host = host;
        _port = port;
        _listener.Prefixes.Add($"http://{_host}:{_port}/");
    }

    public void Start()
    {
        _listener.Start();
        _isRunning = true;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public void Dispose()
    {
        _isRunning = false;
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
        _cts.Dispose();
    }

    public void EnterWaitForChange() => Interlocked.Increment(ref _waitingForChangeCount);
    public void ExitWaitForChange() => Interlocked.Decrement(ref _waitingForChangeCount);

    public string ClaimPrimarySession(string? sessionId, string reason = "initialize")
    {
        string effectiveSid = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N") : sessionId.Trim();
        _sessions[effectiveSid] = DateTimeOffset.UtcNow;

        string? previous;
        lock (_sessionLock)
        {
            previous = _primarySessionId;
            _primarySessionId = effectiveSid;
        }

        if (!string.Equals(previous, effectiveSid, StringComparison.Ordinal))
        {
            string shortNew = FormatShortSessionId(effectiveSid)!;
            if (!string.IsNullOrEmpty(previous))
            {
                string shortOld = FormatShortSessionId(previous)!;
                TeammateChatHub.Instance.AddSystemLog($"主控会话已切换：{shortOld} → {shortNew}（{reason}）。");
                // Wake up any older session parked in sts2_wait_for_change so it yields cleanly.
                VirtualTeammateManager.Instance.NotifyStateChanged("session_superseded");
            }
            else
            {
                TeammateChatHub.Instance.AddSystemLog($"Antigravity 主控会话 {shortNew} 已接入。");
            }
        }

        return effectiveSid;
    }

    public bool IsPrimaryOrUnassigned(string? sessionId)
    {
        lock (_sessionLock)
        {
            if (string.IsNullOrEmpty(_primarySessionId))
                return true;
            // Clients that omit Mcp-Session-Id header are allowed if only 0-1 session exists.
            if (string.IsNullOrEmpty(sessionId))
                return _sessions.Count <= 1;
            return string.Equals(_primarySessionId, sessionId, StringComparison.Ordinal);
        }
    }

    public McpConnectionSnapshot GetConnectionSnapshot()
    {
        long ticks = Interlocked.Read(ref _lastActivityTicks);
        DateTimeOffset? last = ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
        string? primaryShort = FormatShortSessionId(PrimarySessionId);
        return new McpConnectionSnapshot(
            _isRunning,
            _sessions.Count,
            primaryShort,
            Volatile.Read(ref _waitingForChangeCount) > 0,
            _currentTool,
            last,
            Interlocked.Read(ref _totalToolCalls));
    }

    private void TouchActivity()
    {
        Interlocked.Exchange(ref _lastActivityTicks, DateTimeOffset.UtcNow.UtcTicks);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException) when (ct.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                Log.Warn($"[{ModEntry.ModId}] MCP HttpListener accept error: {ex.Message}", 0);
                continue;
            }

            _ = Task.Run(() => HandleContextAsync(ctx), ct);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;
        try
        {
            string path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/');
            if (string.IsNullOrEmpty(path)) path = "/";

            if (path == "/health" && req.HttpMethod == "GET")
            {
                var snap = GetConnectionSnapshot();
                await WriteJsonAsync(resp, 200, new
                {
                    status = "ok",
                    mod = ModEntry.ModId,
                    version = ModEntry.ModVersion,
                    protocol_version = ProtocolVersion,
                    mcp_endpoint = $"http://{_host}:{_port}/mcp",
                    active_sessions = snap.ActiveSessions,
                    primary_session = snap.PrimarySessionShortId,
                    waiting_for_change = snap.IsWaitingForChange,
                    unread_player_chat = TeammateChatHub.Instance.GetUnreadPlayerMessages(markRead: false).Count
                }).ConfigureAwait(false);
                return;
            }

            if (path != "/mcp")
            {
                await WriteJsonAsync(resp, 404, new { error = "Not found. Use POST /mcp or GET /health." }).ConfigureAwait(false);
                return;
            }

            if (req.HttpMethod == "DELETE")
            {
                string? sid = req.Headers["Mcp-Session-Id"];
                if (!string.IsNullOrEmpty(sid))
                {
                    _sessions.TryRemove(sid, out _);
                    lock (_sessionLock)
                    {
                        if (string.Equals(_primarySessionId, sid, StringComparison.Ordinal))
                            _primarySessionId = _sessions.Keys.FirstOrDefault();
                    }
                }
                resp.StatusCode = 200;
                resp.Close();
                return;
            }

            if (req.HttpMethod == "GET")
            {
                resp.StatusCode = 405;
                resp.Headers["Allow"] = "POST, DELETE";
                resp.Close();
                return;
            }

            if (req.HttpMethod != "POST")
            {
                resp.StatusCode = 405;
                resp.Headers["Allow"] = "POST, DELETE";
                resp.Close();
                return;
            }

            TouchActivity();
            string? requestSessionId = req.Headers["Mcp-Session-Id"];
            if (!string.IsNullOrEmpty(requestSessionId))
                _sessions[requestSessionId] = DateTimeOffset.UtcNow;

            string body;
            using (var sr = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
                body = await sr.ReadToEndAsync().ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(body))
            {
                await WriteRpcErrorAsync(resp, 400, null, -32700, "Empty JSON-RPC body").ConfigureAwait(false);
                return;
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                await WriteRpcErrorAsync(resp, 400, null, -32600, "Expected JSON-RPC object").ConfigureAwait(false);
                return;
            }

            string? method = root.TryGetProperty("method", out var mEl) && mEl.ValueKind == JsonValueKind.String
                ? mEl.GetString()
                : null;
            bool hasId = root.TryGetProperty("id", out var idEl) && idEl.ValueKind != JsonValueKind.Null;
            object? rpcId = hasId ? ExtractId(idEl) : null;
            JsonElement paramsEl = root.TryGetProperty("params", out var pEl) ? pEl : default;

            if (string.IsNullOrEmpty(method))
            {
                resp.StatusCode = 202;
                resp.Close();
                return;
            }

            if (!hasId || method.StartsWith("notifications/", StringComparison.Ordinal))
            {
                resp.StatusCode = 202;
                resp.Close();
                return;
            }

            switch (method)
            {
                case "initialize":
                {
                    string sessionId = ClaimPrimarySession(null, "新会话连入");
                    resp.Headers["Mcp-Session-Id"] = sessionId;

                    await WriteRpcResultAsync(resp, rpcId, new
                    {
                        protocolVersion = ProtocolVersion,
                        capabilities = new
                        {
                            tools = new { listChanged = false }
                        },
                        serverInfo = new
                        {
                            name = "sts2-mcp-teammate",
                            version = ModEntry.ModVersion
                        },
                        instructions = "Control a local virtual teammate in Slay the Spire 2 multiplayer runs AND chat with the player directly inside the game's floating chat overlay without Alt-Tab. " +
                                       "1) First call sts2_status (and sts2_inspect_mods once if third-party mods are present), then sts2_teammate_join once the player hosts a multiplayer lobby. " +
                                       "2) Use sts2_chat_send to talk to the player directly in the in-game floating chat window. " +
                                       "3) sts2_observe defaults to compact mode (verbose=false) to save context tokens; pass verbose=true only when you need full relic/potion/power text. Always check combat.tactical_summary before acting. " +
                                       "4) Prefer sts2_execute_turn_batch to play deterministic multi-card turns (including chat/react/play_card/use_potion/end_turn) in ONE round-trip to minimize latency and context growth. " +
                                       "5) Call sts2_wait_for_change (up to 300000ms) while waiting for the player or next turn; if superseded_by_session is true, stop polling unless asked to call sts2_claim_session."
                    }).ConfigureAwait(false);
                    return;
                }

                case "ping":
                {
                    await WriteRpcResultAsync(resp, rpcId, new { }).ConfigureAwait(false);
                    return;
                }

                case "tools/list":
                {
                    await WriteRpcResultAsync(resp, rpcId, new
                    {
                        tools = McpToolRegistry.GetAllTools().Select(t => new
                        {
                            name = t.Name,
                            description = t.Description,
                            inputSchema = t.InputSchema
                        }).ToList()
                    }).ConfigureAwait(false);
                    return;
                }

                case "tools/call":
                {
                    if (paramsEl.ValueKind != JsonValueKind.Object ||
                        !paramsEl.TryGetProperty("name", out var nameEl) ||
                        nameEl.ValueKind != JsonValueKind.String)
                    {
                        await WriteRpcErrorAsync(resp, 200, rpcId, -32602, "Missing tool name in params").ConfigureAwait(false);
                        return;
                    }

                    string toolName = nameEl.GetString()!;
                    JsonElement toolArgs = paramsEl.TryGetProperty("arguments", out var aEl) ? aEl : default;

                    Interlocked.Increment(ref _totalToolCalls);
                    if (toolName != "sts2_wait_for_change")
                        _currentTool = toolName;

                    try
                    {
                        object result = await McpToolRegistry.ExecuteAsync(toolName, toolArgs, requestSessionId).ConfigureAwait(false);
                        TouchActivity();
                        string payloadText = JsonSerializer.Serialize(result, JsonOpts);
                        await WriteRpcResultAsync(resp, rpcId, new
                        {
                            content = new object[]
                            {
                                new { type = "text", text = payloadText }
                            },
                            isError = false
                        }).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        string errPayload = JsonSerializer.Serialize(new
                        {
                            error = ex.Message,
                            exception_type = ex.GetType().Name
                        }, JsonOpts);
                        await WriteRpcResultAsync(resp, rpcId, new
                        {
                            content = new object[]
                            {
                                new { type = "text", text = errPayload }
                            },
                            isError = true
                        }).ConfigureAwait(false);
                    }
                    finally
                    {
                        if (_currentTool == toolName)
                            _currentTool = null;
                    }
                    return;
                }

                default:
                {
                    await WriteRpcErrorAsync(resp, 200, rpcId, -32601, $"Method not found: {method}").ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (JsonException jex)
        {
            await WriteRpcErrorAsync(resp, 400, null, -32700, $"Parse error: {jex.Message}").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] MCP HTTP handler error: {ex}", 0);
            try { await WriteRpcErrorAsync(resp, 500, null, -32603, ex.Message).ConfigureAwait(false); } catch { }
        }
    }

    private static object? ExtractId(JsonElement idEl) => idEl.ValueKind switch
    {
        JsonValueKind.String => idEl.GetString(),
        JsonValueKind.Number => idEl.TryGetInt64(out long l) ? l : idEl.GetDouble(),
        _ => null
    };

    private static Task WriteRpcResultAsync(HttpListenerResponse resp, object? id, object result) =>
        WriteJsonAsync(resp, 200, new { jsonrpc = "2.0", id, result });

    private static Task WriteRpcErrorAsync(HttpListenerResponse resp, int httpStatus, object? id, int code, string message) =>
        WriteJsonAsync(resp, httpStatus, new { jsonrpc = "2.0", id, error = new { code, message } });

    private static async Task WriteJsonAsync(HttpListenerResponse resp, int statusCode, object payload)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        resp.StatusCode = statusCode;
        resp.ContentType = "application/json; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        resp.OutputStream.Close();
    }
}
