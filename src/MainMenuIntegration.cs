using System;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2McpTeammate;

/// <summary>
/// Injects a native-styled "AI 队友 (Antigravity)" menu entry into Slay the Spire 2's Main Menu
/// and provides one-click multiplayer hosting helpers.
/// </summary>
public static class MainMenuIntegration
{
    private const string MenuButtonNodeName = "Sts2McpTeammateMenuButton";

    private static readonly FieldInfo? MultiplayerButtonField =
        typeof(NMainMenu).GetField("_multiplayerButton", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? SettingsButtonField =
        typeof(NMainMenu).GetField("_settingsButton", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? ButtonFocusedMethod =
        typeof(NMainMenu).GetMethod("MainMenuButtonFocused", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? ButtonUnfocusedMethod =
        typeof(NMainMenu).GetMethod("MainMenuButtonUnfocused", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? ButtonLocStringField =
        typeof(NMainMenuTextButton).GetField("_locString", BindingFlags.Instance | BindingFlags.NonPublic);

    private static WeakReference<NMainMenu>? _activeMainMenu;
    private static WeakReference<NMainMenuTextButton>? _activeMenuButton;
    private static bool _subscribed;

    public static void OnMainMenuReady(NMainMenu mainMenu)
    {
        if (mainMenu == null || !GodotObject.IsInstanceValid(mainMenu))
            return;

        _activeMainMenu = new WeakReference<NMainMenu>(mainMenu);
        EnsureSubscribed();

        try
        {
            var templateBtn = (SettingsButtonField?.GetValue(mainMenu) as NMainMenuTextButton)
                ?? (MultiplayerButtonField?.GetValue(mainMenu) as NMainMenuTextButton);
            if (templateBtn == null || !GodotObject.IsInstanceValid(templateBtn))
            {
                Log.Warn($"[{ModEntry.ModId}] Could not find template NMainMenuTextButton on NMainMenu.", 0);
                return;
            }

            var parent = templateBtn.GetParent();
            if (parent == null || !GodotObject.IsInstanceValid(parent))
                return;

            // Avoid duplicating if _Ready runs more than once on the same instance.
            if (parent.GetNodeOrNull<NMainMenuTextButton>(MenuButtonNodeName) is NMainMenuTextButton existing)
            {
                _activeMenuButton = new WeakReference<NMainMenuTextButton>(existing);
                UpdateMenuButtonText(existing);
                return;
            }

            // Duplicate WITHOUT Signals so we do not inherit Settings/Multiplayer click handlers.
            int dupFlags = (int)(Node.DuplicateFlags.Groups | Node.DuplicateFlags.Scripts | Node.DuplicateFlags.UseInstantiation);
            var aiBtn = templateBtn.Duplicate(dupFlags) as NMainMenuTextButton;
            if (aiBtn == null)
            {
                Log.Warn($"[{ModEntry.ModId}] Duplicating NMainMenuTextButton returned null.", 0);
                return;
            }

            aiBtn.Name = MenuButtonNodeName;
            ButtonLocStringField?.SetValue(aiBtn, null);

            parent.AddChild(aiBtn);

            // Place right after Multiplayer button if present, otherwise right before Settings.
            var mpBtn = MultiplayerButtonField?.GetValue(mainMenu) as Node;
            if (mpBtn != null && GodotObject.IsInstanceValid(mpBtn) && mpBtn.GetParent() == parent)
            {
                int targetIdx = Math.Min(mpBtn.GetIndex() + 1, parent.GetChildCount() - 1);
                parent.MoveChild(aiBtn, targetIdx);
            }
            else
            {
                int targetIdx = Math.Max(0, templateBtn.GetIndex());
                parent.MoveChild(aiBtn, targetIdx);
            }

            // Clear _locString again after _Ready() and set localized label text.
            ButtonLocStringField?.SetValue(aiBtn, null);
            UpdateMenuButtonText(aiBtn);
            Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(aiBtn))
                {
                    ButtonLocStringField?.SetValue(aiBtn, null);
                    UpdateMenuButtonText(aiBtn);
                }
            }).CallDeferred();

            // Wire native golden reticle focus/unfocus animations.
            aiBtn.Focused += _ =>
            {
                if (GodotObject.IsInstanceValid(mainMenu) && GodotObject.IsInstanceValid(aiBtn))
                {
                    try { ButtonFocusedMethod?.Invoke(mainMenu, new object[] { aiBtn }); } catch { }
                }
            };
            aiBtn.Unfocused += _ =>
            {
                if (GodotObject.IsInstanceValid(mainMenu) && GodotObject.IsInstanceValid(aiBtn))
                {
                    try { ButtonUnfocusedMethod?.Invoke(mainMenu, new object[] { aiBtn }); } catch { }
                }
            };

            // Open our in-game startup/launcher menu panel when clicked.
            aiBtn.Released += _ =>
            {
                InGameOverlayUi.Instance.EnsureMounted();
                InGameOverlayUi.Instance.OpenLauncherPanel();
            };

            _activeMenuButton = new WeakReference<NMainMenuTextButton>(aiBtn);
            Log.Info($"[{ModEntry.ModId}] Injected 'AI 队友' startup button into Main Menu.", 0);
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Failed to inject Main Menu button: {ex}", 0);
        }
    }

    public static bool CanQuickHostMultiplayer()
    {
        var mm = NGame.Instance?.MainMenu;
        return mm != null && GodotObject.IsInstanceValid(mm);
    }

    public static bool TryQuickHostMultiplayer(out string message)
    {
        try
        {
            var mm = NGame.Instance?.MainMenu;
            if (mm == null || !GodotObject.IsInstanceValid(mm))
            {
                message = "请先返回主菜单后再使用一键创建多人房。";
                return false;
            }

            if (!ModEntry.TryStartServer(out var startErr))
            {
                message = $"MCP 服务启动失败：{startErr}";
                return false;
            }

            InGameOverlayUi.Instance.SetOverlayVisible(true);
            InGameOverlayUi.Instance.CloseLauncherPanel();

            var mpSubmenu = mm.OpenMultiplayerSubmenu();
            if (mpSubmenu == null || !GodotObject.IsInstanceValid(mpSubmenu))
            {
                message = "已启动 MCP 服务，但无法打开多人子菜单，请手动进入多人模式创建房间。";
                return false;
            }

            mpSubmenu.FastHost(GameMode.Standard, false);
            TeammateChatHub.Instance.AddSystemLog("已一键创建标准多人房，等待 Antigravity 加入大厅。");
            message = "已启动 MCP 服务并正在创建多人房间…";
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Quick host multiplayer failed: {ex}", 0);
            message = $"创建多人房失败：{ex.Message}";
            return false;
        }
    }

    private static void EnsureSubscribed()
    {
        if (_subscribed) return;
        _subscribed = true;
        ModEntry.ServerStateChanged += () => MainThreadDispatcher.Post(RefreshMenuButtonLabel);
    }

    private static void RefreshMenuButtonLabel()
    {
        if (_activeMenuButton != null && _activeMenuButton.TryGetTarget(out var btn) && GodotObject.IsInstanceValid(btn))
            UpdateMenuButtonText(btn);
    }

    private static void UpdateMenuButtonText(NMainMenuTextButton btn)
    {
        try
        {
            string labelText = ModEntry.IsServerRunning
                ? "AI 队友 · 运行中"
                : "AI 队友 (Antigravity)";
            if (btn.label != null && GodotObject.IsInstanceValid(btn.label))
            {
                btn.label.SetTextAutoSize(labelText);
            }
        }
        catch { }
    }
}
