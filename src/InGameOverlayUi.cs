using System;
using System.Collections.Generic;
using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;

namespace Sts2McpTeammate;

/// <summary>
/// Persistent in-game Godot UI built purely from built-in Godot nodes (no custom Node subclasses,
/// avoiding Godot.SourceGenerators dependency). Provides:
/// 1. Startup / Launcher & Config modal (opened from Main Menu "AI 队友" button or overlay settings icon)
/// 2. Draggable real-time Antigravity floating chat window + minimized status pill (F8 toggle)
/// </summary>
public sealed class InGameOverlayUi
{
    public static InGameOverlayUi Instance { get; } = new();

    private const string LayerNodeName = "Sts2McpTeammateOverlayLayer";

    private CanvasLayer? _layer;
    private Control? _root;
    private Timer? _tickTimer;

    // Minimized pill
    private PanelContainer? _pillPanel;
    private Label? _pillDotLabel;
    private Label? _pillTextLabel;
    private Label? _pillBadgeLabel;
    private bool _pillDragging;
    private Vector2 _pillDragStartMouse;
    private Vector2 _pillDragStartPos;
    private float _pillDragDistance;

    // Expanded chat window
    private PanelContainer? _chatPanel;
    private Control? _chatHeader;
    private Label? _chatStatusDot;
    private Label? _chatTitleLabel;
    private Label? _chatSubStatusLabel;
    private Button? _chatQuickStartBtn;
    private RichTextLabel? _chatTranscript;
    private LineEdit? _chatInput;
    private bool _chatDragging;
    private Vector2 _chatDragStartMouse;
    private Vector2 _chatDragStartPos;
    private bool _chatWideMode;

    // Launcher / startup modal
    private Control? _launcherBackdrop;
    private PanelContainer? _launcherPanel;
    private Label? _launcherStatusLabel;
    private Label? _launcherFeedbackLabel;
    private Button? _launcherStartStopBtn;
    private Button? _launcherQuickHostBtn;
    private Button? _launcherToggleChatBtn;
    private LineEdit? _portInput;
    private LineEdit? _nameInput;
    private CheckButton? _autoStartCheck;
    private CheckButton? _showOverlayCheck;
    private CheckButton? _showActionLogCheck;

    private bool _overlayVisible;
    private bool _chatExpanded;
    private bool _chatDirty = true;
    private bool _subscribed;
    private readonly List<LineEdit> _trackedInputs = new();

    public bool IsOverlayVisible => _overlayVisible;
    public bool IsChatExpanded => _chatExpanded;
    public bool IsLauncherOpen => _launcherBackdrop != null && GodotObject.IsInstanceValid(_launcherBackdrop) && _launcherBackdrop.Visible;

    public void EnsureMounted()
    {
        MainThreadDispatcher.CaptureMainThread();
        EnsureSubscribed();

        var game = NGame.Instance;
        if (game == null || !GodotObject.IsInstanceValid(game))
            return;

        if (_layer != null && GodotObject.IsInstanceValid(_layer))
            return;

        if (game.GetNodeOrNull<CanvasLayer>(LayerNodeName) is CanvasLayer oldLayer)
        {
            oldLayer.QueueFree();
        }

        try
        {
            BuildUiTree(game);
            // If server already auto-started and config says show overlay on start, show pill.
            if (ModEntry.IsServerRunning && ModEntry.Config.ShowOverlayOnStart)
                SetOverlayVisible(true);
            else
                ApplyVisibilityState();

            RefreshStatusUi();
            RefreshChatTranscript();
            Log.Info($"[{ModEntry.ModId}] In-game overlay UI mounted (CanvasLayer 100).", 0);
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Failed mounting in-game overlay UI: {ex}", 0);
        }
    }

    public void OpenLauncherPanel()
    {
        EnsureMounted();
        if (_launcherBackdrop == null || !GodotObject.IsInstanceValid(_launcherBackdrop))
            return;

        SyncConfigToLauncherFields();
        if (_launcherFeedbackLabel != null && GodotObject.IsInstanceValid(_launcherFeedbackLabel))
            _launcherFeedbackLabel.Text = "";
        _launcherBackdrop.Visible = true;
        RefreshStatusUi();
    }

    public void CloseLauncherPanel()
    {
        ReleaseTrackedInputFocus();
        if (_launcherBackdrop != null && GodotObject.IsInstanceValid(_launcherBackdrop))
            _launcherBackdrop.Visible = false;
    }

    public void SetOverlayVisible(bool visible, bool? expand = null)
    {
        EnsureMounted();
        _overlayVisible = visible;
        if (expand.HasValue)
            _chatExpanded = expand.Value;
        if (_overlayVisible && _chatExpanded)
            TeammateChatHub.Instance.MarkAllReadByPlayer();
        ApplyVisibilityState();
        RefreshStatusUi();
    }

    public void ToggleChatExpanded()
    {
        EnsureMounted();
        if (!_overlayVisible)
        {
            _overlayVisible = true;
            _chatExpanded = true;
        }
        else
        {
            _chatExpanded = !_chatExpanded;
        }

        if (_overlayVisible && _chatExpanded)
        {
            TeammateChatHub.Instance.MarkAllReadByPlayer();
            _chatDirty = true;
            RefreshChatTranscript();
        }
        else
        {
            ReleaseTrackedInputFocus();
        }

        ApplyVisibilityState();
        RefreshStatusUi();
    }

    /// <summary>
    /// Called from Harmony prefix on NGame._Input. Handles F8 toggle and Escape unfocus/close cleanly.
    /// Returns true if the event was consumed and should not propagate to game input handlers.
    /// </summary>
    public bool HandleGlobalInput(InputEvent inputEvent)
    {
        if (inputEvent is not InputEventKey key || !key.Pressed || key.Echo)
            return false;

        if (key.Keycode == Key.F8)
        {
            EnsureMounted();
            if (key.ShiftPressed)
            {
                SetOverlayVisible(!_overlayVisible);
            }
            else
            {
                ToggleChatExpanded();
            }
            return true;
        }

        if (key.Keycode == Key.Escape)
        {
            if (HasAnyTrackedInputFocus())
            {
                ReleaseTrackedInputFocus();
                return true;
            }

            if (IsLauncherOpen)
            {
                CloseLauncherPanel();
                return true;
            }
        }

        return false;
    }

    private void EnsureSubscribed()
    {
        if (_subscribed) return;
        _subscribed = true;

        TeammateChatHub.Instance.Changed += () =>
        {
            _chatDirty = true;
            MainThreadDispatcher.Post(() =>
            {
                if (TeammateChatHub.Instance.ConsumePendingAutoExpand())
                {
                    _overlayVisible = true;
                    _chatExpanded = true;
                    TeammateChatHub.Instance.MarkAllReadByPlayer();
                    ApplyVisibilityState();
                }
                else if (_overlayVisible && _chatExpanded)
                {
                    TeammateChatHub.Instance.MarkAllReadByPlayer();
                }
                RefreshChatTranscript();
                RefreshStatusUi();
            });
        };

        ModEntry.ServerStateChanged += () =>
        {
            MainThreadDispatcher.Post(() =>
            {
                if (ModEntry.IsServerRunning && ModEntry.Config.ShowOverlayOnStart && !_overlayVisible)
                {
                    _overlayVisible = true;
                    ApplyVisibilityState();
                }
                RefreshStatusUi();
            });
        };
    }

    private void BuildUiTree(Node host)
    {
        _trackedInputs.Clear();

        _layer = new CanvasLayer
        {
            Name = LayerNodeName,
            Layer = 100
        };
        host.AddChild(_layer);

        _root = new Control
        {
            Name = "OverlayRoot",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _root.Theme = CreateOverlayTheme();
        _layer.AddChild(_root);

        BuildMinimizedPill(_root);
        BuildExpandedChatWindow(_root);
        BuildLauncherModal(_root);

        _tickTimer = new Timer
        {
            Name = "UiRefreshTimer",
            WaitTime = 0.25,
            Autostart = true
        };
        _tickTimer.Timeout += OnUiTick;
        _layer.AddChild(_tickTimer);
    }

    private void BuildMinimizedPill(Control parent)
    {
        _pillPanel = new PanelContainer
        {
            Name = "FloatingPill",
            MouseFilter = Control.MouseFilterEnum.Stop,
            Position = new Vector2(1580, 74)
        };
        _pillPanel.AddThemeStyleboxOverride("panel", MakeBox(
            bg: new Color(0.08f, 0.10f, 0.16f, 0.90f),
            border: new Color(0.32f, 0.60f, 0.78f, 0.85f),
            borderWidth: 2,
            radius: 18,
            padX: 14,
            padY: 8));
        _pillPanel.GuiInput += OnPillGuiInput;
        parent.AddChild(_pillPanel);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        row.MouseFilter = Control.MouseFilterEnum.Ignore;
        _pillPanel.AddChild(row);

        _pillDotLabel = new Label
        {
            Text = "●",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _pillDotLabel.AddThemeFontSizeOverride("font_size", 14);
        row.AddChild(_pillDotLabel);

        _pillTextLabel = new Label
        {
            Text = "Antigravity · 未启动",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _pillTextLabel.AddThemeFontSizeOverride("font_size", 14);
        _pillTextLabel.AddThemeColorOverride("font_color", new Color(0.93f, 0.96f, 1.0f));
        row.AddChild(_pillTextLabel);

        _pillBadgeLabel = new Label
        {
            Text = "",
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _pillBadgeLabel.AddThemeFontSizeOverride("font_size", 13);
        _pillBadgeLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.78f, 0.35f));
        row.AddChild(_pillBadgeLabel);

        Callable.From(PositionDefaultAnchors).CallDeferred();
    }

    private void BuildExpandedChatWindow(Control parent)
    {
        _chatPanel = new PanelContainer
        {
            Name = "FloatingChatWindow",
            MouseFilter = Control.MouseFilterEnum.Stop,
            Position = new Vector2(1420, 74),
            CustomMinimumSize = new Vector2(430, 510),
            Size = new Vector2(430, 510),
            Visible = false
        };
        _chatPanel.AddThemeStyleboxOverride("panel", MakeBox(
            bg: new Color(0.07f, 0.09f, 0.14f, 0.93f),
            border: new Color(0.76f, 0.62f, 0.34f, 0.85f),
            borderWidth: 2,
            radius: 12,
            padX: 12,
            padY: 10));
        parent.AddChild(_chatPanel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 8);
        _chatPanel.AddChild(vbox);

        // ---- Draggable Header ----
        var headerPanel = new PanelContainer
        {
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        headerPanel.AddThemeStyleboxOverride("panel", MakeBox(
            bg: new Color(0.12f, 0.15f, 0.23f, 0.95f),
            border: new Color(0.30f, 0.42f, 0.58f, 0.50f),
            borderWidth: 1,
            radius: 8,
            padX: 10,
            padY: 6));
        headerPanel.GuiInput += OnChatHeaderGuiInput;
        _chatHeader = headerPanel;
        vbox.AddChild(headerPanel);

        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 6);
        headerPanel.AddChild(headerRow);

        _chatStatusDot = new Label
        {
            Text = "●",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _chatStatusDot.AddThemeFontSizeOverride("font_size", 15);
        headerRow.AddChild(_chatStatusDot);

        _chatTitleLabel = new Label
        {
            Text = "Antigravity 队友聊天窗",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _chatTitleLabel.AddThemeFontSizeOverride("font_size", 15);
        _chatTitleLabel.AddThemeColorOverride("font_color", new Color(0.96f, 0.90f, 0.74f));
        headerRow.AddChild(_chatTitleLabel);

        var settingsBtn = MakeSmallButton("设置", "打开启动菜单与配置");
        settingsBtn.Pressed += OpenLauncherPanel;
        headerRow.AddChild(settingsBtn);

        var resizeBtn = MakeSmallButton("宽屏", "切换紧凑/宽屏尺寸");
        resizeBtn.Pressed += () =>
        {
            _chatWideMode = !_chatWideMode;
            if (_chatPanel != null && GodotObject.IsInstanceValid(_chatPanel))
            {
                var targetSize = _chatWideMode ? new Vector2(560, 620) : new Vector2(430, 510);
                _chatPanel.CustomMinimumSize = targetSize;
                _chatPanel.Size = targetSize;
                ClampControlToViewport(_chatPanel);
            }
            resizeBtn.Text = _chatWideMode ? "标准" : "宽屏";
        };
        headerRow.AddChild(resizeBtn);

        var clearBtn = MakeSmallButton("清空", "清空本地聊天记录");
        clearBtn.Pressed += () => TeammateChatHub.Instance.ClearHistory();
        headerRow.AddChild(clearBtn);

        var minBtn = MakeSmallButton("—", "收起为悬浮胶囊 (F8)");
        minBtn.Pressed += () => SetOverlayVisible(true, expand: false);
        headerRow.AddChild(minBtn);

        // ---- Live Status Strip ----
        var statusRow = new HBoxContainer();
        statusRow.AddThemeConstantOverride("separation", 8);
        vbox.AddChild(statusRow);

        _chatSubStatusLabel = new Label
        {
            Text = "MCP 服务未启动",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _chatSubStatusLabel.AddThemeFontSizeOverride("font_size", 12);
        _chatSubStatusLabel.AddThemeColorOverride("font_color", new Color(0.68f, 0.75f, 0.86f));
        statusRow.AddChild(_chatSubStatusLabel);

        _chatQuickStartBtn = MakeAccentButton("启动服务");
        _chatQuickStartBtn.CustomMinimumSize = new Vector2(78, 26);
        _chatQuickStartBtn.Pressed += () =>
        {
            ModEntry.TryStartServer(out _);
            RefreshStatusUi();
        };
        statusRow.AddChild(_chatQuickStartBtn);

        // ---- Chat Transcript ----
        var transcriptBox = new PanelContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        transcriptBox.AddThemeStyleboxOverride("panel", MakeBox(
            bg: new Color(0.04f, 0.06f, 0.10f, 0.88f),
            border: new Color(0.22f, 0.28f, 0.38f, 0.70f),
            borderWidth: 1,
            radius: 8,
            padX: 10,
            padY: 8));
        vbox.AddChild(transcriptBox);

        _chatTranscript = new RichTextLabel
        {
            BbcodeEnabled = true,
            ScrollFollowing = true,
            SelectionEnabled = true,
            FitContent = false,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _chatTranscript.AddThemeFontSizeOverride("normal_font_size", 14);
        _chatTranscript.AddThemeFontSizeOverride("bold_font_size", 14);
        transcriptBox.AddChild(_chatTranscript);

        // ---- Quick Tactical Chips ----
        var chipRow = new HBoxContainer();
        chipRow.AddThemeConstantOverride("separation", 5);
        vbox.AddChild(chipRow);

        string[] quickPrompts =
        {
            "这回合怎么打？",
            "先别结束回合",
            "走哪条路？",
            "帮我挡一下",
            "你自由发挥"
        };
        foreach (string prompt in quickPrompts)
        {
            string captured = prompt;
            var chip = MakeChipButton(captured);
            chip.Pressed += () => SendPlayerMessageFromUi(captured);
            chipRow.AddChild(chip);
        }

        // ---- Input Row ----
        var inputRow = new HBoxContainer();
        inputRow.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(inputRow);

        _chatInput = new LineEdit
        {
            PlaceholderText = "直接跟 Antigravity 说话… (Enter 发送, Esc 退出输入)",
            ClearButtonEnabled = true,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 36)
        };
        _chatInput.AddThemeStyleboxOverride("normal", MakeBox(
            bg: new Color(0.11f, 0.14f, 0.21f, 0.96f),
            border: new Color(0.32f, 0.44f, 0.62f, 0.85f),
            borderWidth: 1,
            radius: 7,
            padX: 10,
            padY: 4));
        _chatInput.AddThemeStyleboxOverride("focus", MakeBox(
            bg: new Color(0.13f, 0.17f, 0.26f, 0.98f),
            border: new Color(0.42f, 0.82f, 0.98f, 0.95f),
            borderWidth: 2,
            radius: 7,
            padX: 10,
            padY: 4));
        _chatInput.TextSubmitted += text =>
        {
            SendPlayerMessageFromUi(text);
            if (_chatInput != null && GodotObject.IsInstanceValid(_chatInput))
                _chatInput.Text = "";
        };
        RegisterHotkeyIsolatedInput(_chatInput);
        inputRow.AddChild(_chatInput);

        var sendBtn = MakeAccentButton("发送");
        sendBtn.CustomMinimumSize = new Vector2(68, 36);
        sendBtn.Pressed += () =>
        {
            if (_chatInput == null || !GodotObject.IsInstanceValid(_chatInput))
                return;
            string txt = _chatInput.Text;
            if (!string.IsNullOrWhiteSpace(txt))
            {
                SendPlayerMessageFromUi(txt);
                _chatInput.Text = "";
            }
        };
        inputRow.AddChild(sendBtn);
    }

    private void BuildLauncherModal(Control parent)
    {
        var backdrop = new ColorRect
        {
            Name = "LauncherBackdrop",
            Color = new Color(0.02f, 0.03f, 0.06f, 0.66f),
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = false
        };
        backdrop.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        backdrop.GuiInput += ev =>
        {
            if (ev is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left)
                CloseLauncherPanel();
        };
        parent.AddChild(backdrop);
        _launcherBackdrop = backdrop;

        var center = new CenterContainer
        {
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        backdrop.AddChild(center);

        _launcherPanel = new PanelContainer
        {
            Name = "LauncherModalPanel",
            MouseFilter = Control.MouseFilterEnum.Stop,
            CustomMinimumSize = new Vector2(580, 0)
        };
        _launcherPanel.AddThemeStyleboxOverride("panel", MakeBox(
            bg: new Color(0.08f, 0.10f, 0.16f, 0.97f),
            border: new Color(0.84f, 0.69f, 0.36f, 0.92f),
            borderWidth: 2,
            radius: 14,
            padX: 22,
            padY: 18));
        center.AddChild(_launcherPanel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 12);
        _launcherPanel.AddChild(vbox);

        // Title Row
        var titleRow = new HBoxContainer();
        vbox.AddChild(titleRow);

        var title = new Label
        {
            Text = $"AI 队友启动菜单 · Antigravity (v{ModEntry.ModVersion})",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        title.AddThemeFontSizeOverride("font_size", 20);
        title.AddThemeColorOverride("font_color", new Color(0.98f, 0.88f, 0.60f));
        titleRow.AddChild(title);

        var closeBtn = MakeSmallButton("关闭", "Esc 关闭");
        closeBtn.Pressed += CloseLauncherPanel;
        titleRow.AddChild(closeBtn);

        var desc = new Label
        {
            Text = "原生内置 MCP Streamable HTTP 服务端（零反代、零外部桥接）。开启服务后，在 Antigravity 中直连本端点，即可联机并直接通过游戏内悬浮窗实时对话。",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        desc.AddThemeFontSizeOverride("font_size", 13);
        desc.AddThemeColorOverride("font_color", new Color(0.75f, 0.81f, 0.90f));
        vbox.AddChild(desc);

        // Live Status Card
        var statusCard = new PanelContainer();
        statusCard.AddThemeStyleboxOverride("panel", MakeBox(
            bg: new Color(0.05f, 0.07f, 0.12f, 0.92f),
            border: new Color(0.24f, 0.34f, 0.48f, 0.75f),
            borderWidth: 1,
            radius: 8,
            padX: 12,
            padY: 10));
        vbox.AddChild(statusCard);

        _launcherStatusLabel = new Label
        {
            Text = "状态加载中…",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _launcherStatusLabel.AddThemeFontSizeOverride("font_size", 14);
        statusCard.AddChild(_launcherStatusLabel);

        // Primary Action Buttons Row 1
        var primaryRow = new HBoxContainer();
        primaryRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(primaryRow);

        _launcherStartStopBtn = MakeAccentButton("启动 MCP 服务");
        _launcherStartStopBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _launcherStartStopBtn.CustomMinimumSize = new Vector2(0, 40);
        _launcherStartStopBtn.Pressed += OnLauncherStartStopClicked;
        primaryRow.AddChild(_launcherStartStopBtn);

        _launcherQuickHostBtn = MakeGoldButton("启动并一键创建多人房");
        _launcherQuickHostBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _launcherQuickHostBtn.CustomMinimumSize = new Vector2(0, 40);
        _launcherQuickHostBtn.Pressed += () =>
        {
            SaveLauncherConfigFields(restartIfRunning: false);
            bool ok = MainMenuIntegration.TryQuickHostMultiplayer(out string msg);
            SetLauncherFeedback(msg, isError: !ok);
            RefreshStatusUi();
        };
        primaryRow.AddChild(_launcherQuickHostBtn);

        // Secondary Action Buttons Row 2
        var secondaryRow = new HBoxContainer();
        secondaryRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(secondaryRow);

        _launcherToggleChatBtn = MakeNeutralButton("打开游戏内悬浮聊天窗 (F8)");
        _launcherToggleChatBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _launcherToggleChatBtn.CustomMinimumSize = new Vector2(0, 36);
        _launcherToggleChatBtn.Pressed += () =>
        {
            if (_overlayVisible && _chatExpanded)
            {
                SetOverlayVisible(false);
            }
            else
            {
                SetOverlayVisible(true, expand: true);
                CloseLauncherPanel();
            }
            RefreshStatusUi();
        };
        secondaryRow.AddChild(_launcherToggleChatBtn);

        var copyCfgBtn = MakeNeutralButton("复制 mcp_config.json 配置");
        copyCfgBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        copyCfgBtn.CustomMinimumSize = new Vector2(0, 36);
        copyCfgBtn.Pressed += () =>
        {
            string snippet =
                "{\n" +
                "  \"mcpServers\": {\n" +
                "    \"sts2-teammate\": {\n" +
                $"      \"url\": \"{ModEntry.EndpointUrl}\"\n" +
                "    }\n" +
                "  }\n" +
                "}";
            DisplayServer.ClipboardSet(snippet);
            SetLauncherFeedback($"已复制直连配置到剪贴板（{ModEntry.EndpointUrl}）。", isError: false);
        };
        secondaryRow.AddChild(copyCfgBtn);

        vbox.AddChild(new HSeparator());

        // Settings Section
        var cfgGrid = new HBoxContainer();
        cfgGrid.AddThemeConstantOverride("separation", 12);
        vbox.AddChild(cfgGrid);

        var portCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var portLbl = new Label { Text = "MCP 监听端口" };
        portLbl.AddThemeFontSizeOverride("font_size", 13);
        portCol.AddChild(portLbl);
        _portInput = new LineEdit { PlaceholderText = "15529", CustomMinimumSize = new Vector2(0, 32) };
        RegisterHotkeyIsolatedInput(_portInput);
        portCol.AddChild(_portInput);
        cfgGrid.AddChild(portCol);

        var nameCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var nameLbl = new Label { Text = "默认 AI 队友昵称" };
        nameLbl.AddThemeFontSizeOverride("font_size", 13);
        nameCol.AddChild(nameLbl);
        _nameInput = new LineEdit { PlaceholderText = "Antigravity", CustomMinimumSize = new Vector2(0, 32) };
        RegisterHotkeyIsolatedInput(_nameInput);
        nameCol.AddChild(_nameInput);
        cfgGrid.AddChild(nameCol);

        _autoStartCheck = new CheckButton { Text = "进入游戏时自动启动 MCP 服务（否则需手动在本菜单启动）" };
        _autoStartCheck.Toggled += val =>
        {
            ModEntry.Config.AutoStartServer = val;
            ModEntry.SaveConfig();
        };
        vbox.AddChild(_autoStartCheck);

        _showOverlayCheck = new CheckButton { Text = "启动 MCP 服务后自动显示悬浮聊天胶囊（F8 展开/收起，Shift+F8 隐藏）" };
        _showOverlayCheck.Toggled += val =>
        {
            ModEntry.Config.ShowOverlayOnStart = val;
            ModEntry.SaveConfig();
        };
        vbox.AddChild(_showOverlayCheck);

        _showActionLogCheck = new CheckButton { Text = "在悬浮聊天窗中穿插显示 AI 出牌 / 路线投票简报" };
        _showActionLogCheck.Toggled += val =>
        {
            ModEntry.Config.ShowActionLogsInChat = val;
            ModEntry.SaveConfig();
            _chatDirty = true;
            RefreshChatTranscript();
        };
        vbox.AddChild(_showActionLogCheck);

        var saveRow = new HBoxContainer();
        saveRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(saveRow);

        _launcherFeedbackLabel = new Label
        {
            Text = "",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _launcherFeedbackLabel.AddThemeFontSizeOverride("font_size", 13);
        saveRow.AddChild(_launcherFeedbackLabel);

        var saveBtn = MakeAccentButton("保存配置");
        saveBtn.CustomMinimumSize = new Vector2(106, 34);
        saveBtn.Pressed += () =>
        {
            SaveLauncherConfigFields(restartIfRunning: true);
            RefreshStatusUi();
        };
        saveRow.AddChild(saveBtn);
    }

    private void OnLauncherStartStopClicked()
    {
        if (ModEntry.IsServerRunning)
        {
            ModEntry.StopServer();
            SetLauncherFeedback("MCP 服务已停止。", isError: false);
        }
        else
        {
            SaveLauncherConfigFields(restartIfRunning: false);
            if (ModEntry.TryStartServer(out var err))
            {
                if (ModEntry.Config.ShowOverlayOnStart)
                    SetOverlayVisible(true);
                SetLauncherFeedback($"MCP 服务已启动：{ModEntry.EndpointUrl}", isError: false);
            }
            else
            {
                SetLauncherFeedback($"启动失败：{err}", isError: true);
            }
        }
        RefreshStatusUi();
    }

    private void SyncConfigToLauncherFields()
    {
        if (_portInput != null && GodotObject.IsInstanceValid(_portInput))
            _portInput.Text = ModEntry.Config.Port.ToString();
        if (_nameInput != null && GodotObject.IsInstanceValid(_nameInput))
            _nameInput.Text = ModEntry.Config.DefaultTeammateName;
        if (_autoStartCheck != null && GodotObject.IsInstanceValid(_autoStartCheck))
            _autoStartCheck.SetPressedNoSignal(ModEntry.Config.AutoStartServer);
        if (_showOverlayCheck != null && GodotObject.IsInstanceValid(_showOverlayCheck))
            _showOverlayCheck.SetPressedNoSignal(ModEntry.Config.ShowOverlayOnStart);
        if (_showActionLogCheck != null && GodotObject.IsInstanceValid(_showActionLogCheck))
            _showActionLogCheck.SetPressedNoSignal(ModEntry.Config.ShowActionLogsInChat);
    }

    private void SaveLauncherConfigFields(bool restartIfRunning)
    {
        int oldPort = ModEntry.Config.Port;
        if (_portInput != null && GodotObject.IsInstanceValid(_portInput))
        {
            if (int.TryParse(_portInput.Text.Trim(), out int port) && port >= 1024 && port <= 65535)
                ModEntry.Config.Port = port;
            else
                SetLauncherFeedback("端口须为 1024~65535 之间的整数，已保留原端口。", isError: true);
        }

        if (_nameInput != null && GodotObject.IsInstanceValid(_nameInput))
        {
            string nm = _nameInput.Text.Trim();
            if (!string.IsNullOrEmpty(nm))
                ModEntry.Config.DefaultTeammateName = nm;
        }

        ModEntry.SaveConfig();

        if (restartIfRunning && ModEntry.IsServerRunning && oldPort != ModEntry.Config.Port)
        {
            if (ModEntry.TryRestartServer(out var err))
                SetLauncherFeedback($"配置已保存，MCP 服务已重启到 {ModEntry.EndpointUrl}。", isError: false);
            else
                SetLauncherFeedback($"配置已保存，但重启失败：{err}", isError: true);
        }
        else if (restartIfRunning)
        {
            SetLauncherFeedback($"配置已保存到 {ModEntry.GetConfigPath()}", isError: false);
        }
    }

    private void SetLauncherFeedback(string text, bool isError)
    {
        if (_launcherFeedbackLabel == null || !GodotObject.IsInstanceValid(_launcherFeedbackLabel))
            return;
        _launcherFeedbackLabel.Text = text;
        _launcherFeedbackLabel.AddThemeColorOverride("font_color",
            isError ? new Color(1.0f, 0.45f, 0.45f) : new Color(0.45f, 0.90f, 0.65f));
    }

    private void SendPlayerMessageFromUi(string rawText)
    {
        string text = (rawText ?? "").Trim();
        if (string.IsNullOrEmpty(text))
            return;

        if (!ModEntry.IsServerRunning)
        {
            if (!ModEntry.TryStartServer(out var err))
            {
                TeammateChatHub.Instance.AddSystemLog($"无法发送，MCP 服务未启动且自动启动失败：{err}");
                return;
            }
        }

        TeammateChatHub.Instance.AddPlayerMessage(text, "你");
        _chatDirty = true;
        RefreshChatTranscript();
        RefreshStatusUi();
    }

    private void OnUiTick()
    {
        RefreshStatusUi();
        if (_chatDirty)
            RefreshChatTranscript();
    }

    private void ApplyVisibilityState()
    {
        if (_pillPanel != null && GodotObject.IsInstanceValid(_pillPanel))
            _pillPanel.Visible = _overlayVisible && !_chatExpanded;
        if (_chatPanel != null && GodotObject.IsInstanceValid(_chatPanel))
            _chatPanel.Visible = _overlayVisible && _chatExpanded;
    }

    private void RefreshStatusUi()
    {
        var snap = ModEntry.Server?.GetConnectionSnapshot() ?? new McpConnectionSnapshot(false, 0, null, false, null, null, 0);
        int unread = TeammateChatHub.Instance.UnreadForPlayer;
        string sessionTag = string.IsNullOrEmpty(snap.PrimarySessionShortId) ? "" : $" [{snap.PrimarySessionShortId}]";

        Color dotColor;
        string shortState;
        string detailedState;

        if (!snap.IsRunning)
        {
            dotColor = new Color(0.55f, 0.58f, 0.65f);
            shortState = "未启动";
            detailedState = string.IsNullOrEmpty(ModEntry.LastServerError)
                ? "MCP 服务未启动 · 点击右侧启动或从主菜单开启"
                : $"MCP 启动失败：{ModEntry.LastServerError}";
        }
        else if (!string.IsNullOrEmpty(snap.CurrentTool))
        {
            dotColor = new Color(0.32f, 0.88f, 1.0f);
            shortState = "思考/操作中";
            detailedState = $"Antigravity{sessionTag} 正在执行：{FormatToolLabel(snap.CurrentTool)}";
        }
        else if (snap.IsWaitingForChange)
        {
            dotColor = new Color(0.30f, 0.92f, 0.58f);
            shortState = "实时在线";
            detailedState = $"Antigravity{sessionTag} 实时待命中 · 发消息将毫秒级送达";
        }
        else if (snap.IsRecentlyActive)
        {
            dotColor = new Color(0.55f, 0.92f, 0.45f);
            shortState = "已连接";
            detailedState = $"Antigravity{sessionTag} 已连接（累计 {snap.TotalToolCalls} 次调用）";
        }
        else
        {
            dotColor = new Color(0.98f, 0.76f, 0.30f);
            shortState = "等待连接";
            detailedState = $"监听中 {ModEntry.EndpointUrl} · 等待 Antigravity 连入";
        }

        // Update Pill
        if (_pillDotLabel != null && GodotObject.IsInstanceValid(_pillDotLabel))
            _pillDotLabel.AddThemeColorOverride("font_color", dotColor);
        if (_pillTextLabel != null && GodotObject.IsInstanceValid(_pillTextLabel))
            _pillTextLabel.Text = $"{ModEntry.Config.DefaultTeammateName} · {shortState}";
        if (_pillBadgeLabel != null && GodotObject.IsInstanceValid(_pillBadgeLabel))
        {
            _pillBadgeLabel.Visible = unread > 0;
            _pillBadgeLabel.Text = unread > 0 ? $"[+{unread}]" : "";
        }

        // Update Chat Window Header & SubStatus
        if (_chatStatusDot != null && GodotObject.IsInstanceValid(_chatStatusDot))
            _chatStatusDot.AddThemeColorOverride("font_color", dotColor);
        if (_chatSubStatusLabel != null && GodotObject.IsInstanceValid(_chatSubStatusLabel))
            _chatSubStatusLabel.Text = detailedState;
        if (_chatQuickStartBtn != null && GodotObject.IsInstanceValid(_chatQuickStartBtn))
            _chatQuickStartBtn.Visible = !snap.IsRunning;

        // Update Launcher Modal
        if (_launcherBackdrop != null && GodotObject.IsInstanceValid(_launcherBackdrop) && _launcherBackdrop.Visible)
        {
            int botCount = VirtualTeammateManager.Instance.GetBots().Count;
            string primaryLabel = string.IsNullOrEmpty(snap.PrimarySessionShortId) ? "无" : snap.PrimarySessionShortId;
            var warnings = StateObserver.GetCompatibilityWarnings();
            string warnBlock = warnings.Count > 0
                ? "\n⚠ 兼容预警：" + string.Join("\n⚠ ", warnings)
                : "";
            if (_launcherStatusLabel != null && GodotObject.IsInstanceValid(_launcherStatusLabel))
            {
                _launcherStatusLabel.Text =
                    $"服务状态：{(snap.IsRunning ? "运行中" : "已停止")}    |    连接状态：{shortState}    |    主控会话：{primaryLabel}\n" +
                    $"原生 MCP 地址：{ModEntry.EndpointUrl}\n" +
                    $"已接入虚拟队友：{botCount} 人    |    快捷键：F8 展开/收起聊天窗，Shift+F8 隐藏{warnBlock}";
            }

            if (_launcherStartStopBtn != null && GodotObject.IsInstanceValid(_launcherStartStopBtn))
                _launcherStartStopBtn.Text = snap.IsRunning ? "停止 MCP 服务" : "启动 MCP 服务";

            if (_launcherQuickHostBtn != null && GodotObject.IsInstanceValid(_launcherQuickHostBtn))
                _launcherQuickHostBtn.Disabled = !MainMenuIntegration.CanQuickHostMultiplayer();

            if (_launcherToggleChatBtn != null && GodotObject.IsInstanceValid(_launcherToggleChatBtn))
                _launcherToggleChatBtn.Text = _overlayVisible ? "关闭悬浮聊天窗 (F8)" : "打开游戏内悬浮聊天窗 (F8)";
        }
    }

    private void RefreshChatTranscript()
    {
        if (_chatTranscript == null || !GodotObject.IsInstanceValid(_chatTranscript))
            return;

        _chatDirty = false;
        var entries = TeammateChatHub.Instance.GetSnapshot(includeSystem: ModEntry.Config.ShowActionLogsInChat);

        var sb = new StringBuilder();
        if (entries.Count == 0)
        {
            sb.AppendLine("[color=#8EA0BE]欢迎使用游戏内 Antigravity 实时聊天窗（纯原生 MCP，无反代）。[/color]");
            sb.AppendLine("[color=#70829F]1. 点击上方启动服务（或从主菜单「AI 队友」一键开房）。[/color]");
            sb.AppendLine("[color=#70829F]2. 在 Antigravity 中说一次“连上杀戮尖塔 2 队友模式并通过游戏内悬浮窗跟我实时协作”。[/color]");
            sb.AppendLine("[color=#70829F]3. 之后打牌全程直接在这里发消息，无需切出游戏！[/color]");
        }
        else
        {
            foreach (var m in entries)
            {
                string time = m.TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
                string safeSender = EscapeBbCode(m.Sender);
                string safeText = EscapeBbCode(m.Text);

                if (m.Role == "player")
                {
                    string receipt = m.ReadByAgent
                        ? "[color=#54D996]✓ 已读[/color]"
                        : "[color=#8D99AE]等待接收…[/color]";
                    sb.AppendLine($"[color=#F6C873][b]{safeSender}[/b][/color] [color=#6C7890]{time}[/color] {receipt}");
                    sb.AppendLine($"[color=#FFF5DF]{safeText}[/color]\n");
                }
                else if (m.Role == "assistant")
                {
                    string tagStr = string.IsNullOrEmpty(m.Tag) ? "" : $" [color=#A6E3FF][{EscapeBbCode(m.Tag)}][/color]";
                    sb.AppendLine($"[color=#5EE4FF][b]{safeSender}[/b][/color]{tagStr} [color=#6C7890]{time}[/color]");
                    sb.AppendLine($"[color=#E6F7FF]{safeText}[/color]\n");
                }
                else
                {
                    sb.AppendLine($"[color=#7E8BA4]• {time}  {safeText}[/color]");
                }
            }
        }

        _chatTranscript.Text = sb.ToString();
    }

    private void OnPillGuiInput(InputEvent ev)
    {
        if (_pillPanel == null || !GodotObject.IsInstanceValid(_pillPanel))
            return;

        if (ev is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.Pressed)
            {
                _pillDragging = true;
                _pillDragDistance = 0f;
                _pillDragStartMouse = mb.GlobalPosition;
                _pillDragStartPos = _pillPanel.Position;
            }
            else if (_pillDragging)
            {
                _pillDragging = false;
                if (_pillDragDistance < 6f)
                    ToggleChatExpanded();
            }
            _pillPanel.AcceptEvent();
        }
        else if (ev is InputEventMouseMotion mm && _pillDragging)
        {
            Vector2 delta = mm.GlobalPosition - _pillDragStartMouse;
            _pillDragDistance = Math.Max(_pillDragDistance, delta.Length());
            _pillPanel.Position = _pillDragStartPos + delta;
            ClampControlToViewport(_pillPanel);
            _pillPanel.AcceptEvent();
        }
    }

    private void OnChatHeaderGuiInput(InputEvent ev)
    {
        if (_chatPanel == null || !GodotObject.IsInstanceValid(_chatPanel) || _chatHeader == null)
            return;

        if (ev is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.Pressed)
            {
                _chatDragging = true;
                _chatDragStartMouse = mb.GlobalPosition;
                _chatDragStartPos = _chatPanel.Position;
            }
            else
            {
                _chatDragging = false;
            }
            _chatHeader.AcceptEvent();
        }
        else if (ev is InputEventMouseMotion mm && _chatDragging)
        {
            _chatPanel.Position = _chatDragStartPos + (mm.GlobalPosition - _chatDragStartMouse);
            ClampControlToViewport(_chatPanel);
            _chatHeader.AcceptEvent();
        }
    }

    private void PositionDefaultAnchors()
    {
        if (_root == null || !GodotObject.IsInstanceValid(_root))
            return;

        Vector2 vp = _root.GetViewportRect().Size;
        if (vp.X <= 100 || vp.Y <= 100)
            vp = new Vector2(1920, 1080);

        if (_pillPanel != null && GodotObject.IsInstanceValid(_pillPanel))
        {
            _pillPanel.Position = new Vector2(Math.Max(20, vp.X - 280), 74);
            ClampControlToViewport(_pillPanel);
        }

        if (_chatPanel != null && GodotObject.IsInstanceValid(_chatPanel))
        {
            _chatPanel.Position = new Vector2(Math.Max(20, vp.X - _chatPanel.Size.X - 24), 74);
            ClampControlToViewport(_chatPanel);
        }
    }

    private void ClampControlToViewport(Control ctrl)
    {
        if (_root == null || !GodotObject.IsInstanceValid(_root) || !GodotObject.IsInstanceValid(ctrl))
            return;

        Vector2 vp = _root.GetViewportRect().Size;
        if (vp.X <= 100 || vp.Y <= 100)
            return;

        Vector2 sz = ctrl.Size;
        float maxX = Math.Max(8, vp.X - Math.Max(sz.X, 120) - 8);
        float maxY = Math.Max(8, vp.Y - Math.Max(sz.Y, 44) - 8);
        ctrl.Position = new Vector2(
            Math.Clamp(ctrl.Position.X, 8, maxX),
            Math.Clamp(ctrl.Position.Y, 8, maxY));
    }

    private void RegisterHotkeyIsolatedInput(LineEdit input)
    {
        _trackedInputs.Add(input);
        input.FocusEntered += () =>
        {
            try { NHotkeyManager.Instance?.AddBlockingScreen(input); } catch { }
        };
        input.FocusExited += () =>
        {
            try { NHotkeyManager.Instance?.RemoveBlockingScreen(input); } catch { }
        };
    }

    private bool HasAnyTrackedInputFocus()
    {
        foreach (var inp in _trackedInputs)
        {
            if (GodotObject.IsInstanceValid(inp) && inp.HasFocus())
                return true;
        }
        return false;
    }

    private void ReleaseTrackedInputFocus()
    {
        foreach (var inp in _trackedInputs)
        {
            if (GodotObject.IsInstanceValid(inp))
            {
                if (inp.HasFocus())
                    inp.ReleaseFocus();
                try { NHotkeyManager.Instance?.RemoveBlockingScreen(inp); } catch { }
            }
        }
    }

    private static Theme CreateOverlayTheme()
    {
        var theme = new Theme();
        Font? font = null;
        try
        {
            font = FontManager.GetSubstituteFont("zhs", FontType.Regular);
        }
        catch { }

        if (font == null)
        {
            font = new SystemFont
            {
                FontNames = new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI", "SimHei" }
            };
        }

        theme.DefaultFont = font;
        theme.DefaultFontSize = 14;
        return theme;
    }

    private static StyleBoxFlat MakeBox(Color bg, Color border, int borderWidth, int radius, int padX, int padY)
    {
        return new StyleBoxFlat
        {
            BgColor = bg,
            BorderColor = border,
            BorderWidthLeft = borderWidth,
            BorderWidthTop = borderWidth,
            BorderWidthRight = borderWidth,
            BorderWidthBottom = borderWidth,
            CornerRadiusTopLeft = radius,
            CornerRadiusTopRight = radius,
            CornerRadiusBottomLeft = radius,
            CornerRadiusBottomRight = radius,
            ContentMarginLeft = padX,
            ContentMarginRight = padX,
            ContentMarginTop = padY,
            ContentMarginBottom = padY
        };
    }

    private static Button MakeSmallButton(string text, string tooltip)
    {
        var btn = new Button
        {
            Text = text,
            TooltipText = tooltip,
            FocusMode = Control.FocusModeEnum.None
        };
        btn.AddThemeFontSizeOverride("font_size", 12);
        btn.AddThemeStyleboxOverride("normal", MakeBox(new Color(0.18f, 0.22f, 0.32f, 0.90f), new Color(0.35f, 0.44f, 0.58f, 0.65f), 1, 5, 8, 3));
        btn.AddThemeStyleboxOverride("hover", MakeBox(new Color(0.25f, 0.31f, 0.44f, 0.95f), new Color(0.55f, 0.74f, 0.94f, 0.90f), 1, 5, 8, 3));
        btn.AddThemeStyleboxOverride("pressed", MakeBox(new Color(0.14f, 0.18f, 0.27f, 0.95f), new Color(0.45f, 0.65f, 0.85f, 0.90f), 1, 5, 8, 3));
        return btn;
    }

    private static Button MakeChipButton(string text)
    {
        var btn = new Button
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.None,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        btn.AddThemeFontSizeOverride("font_size", 11);
        btn.AddThemeColorOverride("font_color", new Color(0.84f, 0.91f, 1.0f));
        btn.AddThemeStyleboxOverride("normal", MakeBox(new Color(0.12f, 0.17f, 0.26f, 0.88f), new Color(0.26f, 0.38f, 0.56f, 0.65f), 1, 10, 6, 4));
        btn.AddThemeStyleboxOverride("hover", MakeBox(new Color(0.18f, 0.26f, 0.39f, 0.95f), new Color(0.42f, 0.72f, 0.96f, 0.90f), 1, 10, 6, 4));
        btn.AddThemeStyleboxOverride("pressed", MakeBox(new Color(0.10f, 0.15f, 0.23f, 0.95f), new Color(0.42f, 0.72f, 0.96f, 0.90f), 1, 10, 6, 4));
        return btn;
    }

    private static Button MakeAccentButton(string text)
    {
        var btn = new Button
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.None
        };
        btn.AddThemeFontSizeOverride("font_size", 14);
        btn.AddThemeColorOverride("font_color", new Color(0.97f, 0.99f, 1.0f));
        btn.AddThemeStyleboxOverride("normal", MakeBox(new Color(0.13f, 0.44f, 0.62f, 0.95f), new Color(0.36f, 0.76f, 0.95f, 0.90f), 1, 7, 12, 6));
        btn.AddThemeStyleboxOverride("hover", MakeBox(new Color(0.17f, 0.54f, 0.74f, 0.98f), new Color(0.54f, 0.88f, 1.0f, 0.98f), 1, 7, 12, 6));
        btn.AddThemeStyleboxOverride("pressed", MakeBox(new Color(0.10f, 0.36f, 0.52f, 0.98f), new Color(0.36f, 0.76f, 0.95f, 0.90f), 1, 7, 12, 6));
        return btn;
    }

    private static Button MakeGoldButton(string text)
    {
        var btn = new Button
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.None
        };
        btn.AddThemeFontSizeOverride("font_size", 14);
        btn.AddThemeColorOverride("font_color", new Color(1.0f, 0.96f, 0.85f));
        btn.AddThemeStyleboxOverride("normal", MakeBox(new Color(0.50f, 0.37f, 0.14f, 0.95f), new Color(0.88f, 0.72f, 0.34f, 0.92f), 1, 7, 12, 6));
        btn.AddThemeStyleboxOverride("hover", MakeBox(new Color(0.62f, 0.46f, 0.18f, 0.98f), new Color(1.0f, 0.86f, 0.48f, 0.98f), 1, 7, 12, 6));
        btn.AddThemeStyleboxOverride("pressed", MakeBox(new Color(0.40f, 0.29f, 0.11f, 0.98f), new Color(0.88f, 0.72f, 0.34f, 0.92f), 1, 7, 12, 6));
        btn.AddThemeStyleboxOverride("disabled", MakeBox(new Color(0.16f, 0.17f, 0.21f, 0.75f), new Color(0.30f, 0.32f, 0.38f, 0.55f), 1, 7, 12, 6));
        return btn;
    }

    private static Button MakeNeutralButton(string text)
    {
        var btn = new Button
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.None
        };
        btn.AddThemeFontSizeOverride("font_size", 13);
        btn.AddThemeColorOverride("font_color", new Color(0.90f, 0.94f, 1.0f));
        btn.AddThemeStyleboxOverride("normal", MakeBox(new Color(0.15f, 0.19f, 0.28f, 0.92f), new Color(0.34f, 0.42f, 0.56f, 0.78f), 1, 7, 10, 6));
        btn.AddThemeStyleboxOverride("hover", MakeBox(new Color(0.21f, 0.27f, 0.39f, 0.96f), new Color(0.50f, 0.64f, 0.84f, 0.90f), 1, 7, 10, 6));
        btn.AddThemeStyleboxOverride("pressed", MakeBox(new Color(0.12f, 0.16f, 0.24f, 0.96f), new Color(0.40f, 0.54f, 0.74f, 0.90f), 1, 7, 10, 6));
        return btn;
    }

    private static string EscapeBbCode(string s)
    {
        return (s ?? "").Replace("[", "[lb]");
    }

    private static string FormatToolLabel(string toolName) => toolName switch
    {
        "sts2_observe" => "观察局势",
        "sts2_status" => "检查状态",
        "sts2_teammate_join" => "加入联机房间",
        "sts2_teammate_lobby_action" => "大厅操作",
        "sts2_play_card" => "打出卡牌",
        "sts2_execute_turn_batch" => "批量执行回合计划",
        "sts2_end_turn" => "结束回合",
        "sts2_use_potion" => "使用药水",
        "sts2_map_vote" => "地图路线投票",
        "sts2_room_action" => "房间交互",
        "sts2_answer_choice" => "处理选牌弹窗",
        "sts2_react" => "发送表情",
        "sts2_chat_send" => "回复聊天",
        "sts2_chat_read" => "读取聊天",
        "sts2_claim_session" => "接管主控会话",
        "sts2_inspect_mods" => "检查已加载 Mod",
        _ => toolName
    };
}
