using System;
using System.IO;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

[assembly: AssemblyVersion("0.4.6.0")]
[assembly: TargetFramework(".NETCoreApp,Version=v9.0")]

namespace Sts2McpTeammate;

public sealed class ModConfig
{
    public int Port { get; set; } = 15529;
    public string BindHost { get; set; } = "127.0.0.1";
    public string DefaultTeammateName { get; set; } = "Antigravity";
    public bool AutoAcceptLobbySync { get; set; } = true;
    public bool AutoStartServer { get; set; } = false;
    public bool ShowOverlayOnStart { get; set; } = true;
    public bool ShowActionLogsInChat { get; set; } = true;
    public bool AutoVoteSinglePath { get; set; } = true;
}

[ModInitializer("Initialize")]
public static class ModEntry
{
    public const string ModId = "Sts2McpTeammate";
    public const string ModVersion = "0.4.6";

    private static readonly object InitLock = new();
    private static readonly object ServerLock = new();
    private static bool _initialized;
    private static Harmony? _harmony;

    public static ModConfig Config { get; private set; } = new();
    public static McpHttpServer? Server { get; private set; }
    public static string? LastServerError { get; private set; }

    public static event Action? ServerStateChanged;

    public static bool IsServerRunning
    {
        get
        {
            lock (ServerLock)
                return Server != null && Server.IsRunning;
        }
    }

    public static string EndpointUrl => $"http://{Config.BindHost}:{Config.Port}/mcp";

    public static void Initialize()
    {
        lock (InitLock)
        {
            if (_initialized) return;
            _initialized = true;
        }

        try
        {
            Config = LoadOrCreateConfig();

            _harmony = new Harmony("com.antigravity.sts2.mcpteammate");
            HarmonyPatches.Apply(_harmony);

            bool envAutoStart = string.Equals(Environment.GetEnvironmentVariable("STS2_MCP_AUTOSTART"), "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Environment.GetEnvironmentVariable("STS2_MCP_AUTOSTART"), "true", StringComparison.OrdinalIgnoreCase);

            if (Config.AutoStartServer || envAutoStart)
            {
                TryStartServer(out _);
            }
            else
            {
                Log.Info($"[{ModId}] Initialized v{ModVersion} in standby mode. Start MCP service from the in-game 'AI 队友' menu (or enable AutoStartServer in config).", 0);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModId}] Initialization failed: {ex}", 0);
        }
    }

    public static bool TryStartServer(out string? error)
    {
        lock (ServerLock)
        {
            if (Server != null && Server.IsRunning)
            {
                error = null;
                return true;
            }

            try
            {
                Server?.Dispose();
                var srv = new McpHttpServer(Config.BindHost, Config.Port);
                srv.Start();
                Server = srv;
                LastServerError = null;
                error = null;

                Log.Info($"[{ModId}] Native MCP Streamable HTTP started: {EndpointUrl}", 0);
                TeammateChatHub.Instance.AddSystemLog($"MCP 服务已启动：{EndpointUrl}");
                foreach (var w in StateObserver.GetCompatibilityWarnings())
                    TeammateChatHub.Instance.AddSystemLog($"⚠ {w}");
            }
            catch (Exception ex)
            {
                Server = null;
                LastServerError = ex.Message;
                error = ex.Message;
                Log.Error($"[{ModId}] Failed to start MCP server on {EndpointUrl}: {ex}", 0);
                TeammateChatHub.Instance.AddSystemLog($"启动 MCP 服务失败：{ex.Message}");
                RaiseServerStateChanged();
                return false;
            }
        }

        RaiseServerStateChanged();
        return true;
    }

    public static void StopServer()
    {
        bool wasRunning;
        lock (ServerLock)
        {
            wasRunning = Server != null && Server.IsRunning;
            try { Server?.Dispose(); } catch { }
            Server = null;
            LastServerError = null;
        }

        if (wasRunning)
        {
            Log.Info($"[{ModId}] Native MCP Streamable HTTP stopped.", 0);
            TeammateChatHub.Instance.AddSystemLog("MCP 服务已停止。");
        }
        RaiseServerStateChanged();
    }

    public static bool TryRestartServer(out string? error)
    {
        StopServer();
        return TryStartServer(out error);
    }

    public static void Shutdown()
    {
        StopServer();
    }

    public static string GetConfigPath()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ModId);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "config.json");
    }

    public static void SaveConfig()
    {
        try
        {
            if (Config.Port < 1024 || Config.Port > 65535) Config.Port = 15529;
            if (string.IsNullOrWhiteSpace(Config.BindHost)) Config.BindHost = "127.0.0.1";
            if (string.IsNullOrWhiteSpace(Config.DefaultTeammateName)) Config.DefaultTeammateName = "Antigravity";

            string path = GetConfigPath();
            File.WriteAllText(path, JsonSerializer.Serialize(Config, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModId}] Failed to save config: {ex.Message}", 0);
        }
    }

    private static ModConfig LoadOrCreateConfig()
    {
        try
        {
            string path = GetConfigPath();

            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<ModConfig>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
                if (loaded != null)
                {
                    if (loaded.Port < 1024 || loaded.Port > 65535) loaded.Port = 15529;
                    if (string.IsNullOrWhiteSpace(loaded.BindHost)) loaded.BindHost = "127.0.0.1";
                    if (string.IsNullOrWhiteSpace(loaded.DefaultTeammateName)) loaded.DefaultTeammateName = "Antigravity";
                    return loaded;
                }
            }

            var cfg = new ModConfig();
            string envPort = Environment.GetEnvironmentVariable("STS2_MCP_PORT") ?? "";
            if (int.TryParse(envPort, out int parsed) && parsed >= 1024 && parsed <= 65535)
                cfg.Port = parsed;

            File.WriteAllText(path, JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true }));
            return cfg;
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModId}] Failed to load config, using defaults: {ex.Message}", 0);
            return new ModConfig();
        }
    }

    private static void RaiseServerStateChanged()
    {
        try { ServerStateChanged?.Invoke(); }
        catch { }
    }
}
