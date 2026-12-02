using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Models;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2McpTeammate;

public sealed record McpToolDefinition(string Name, string Description, object InputSchema);

public static class McpToolRegistry
{
    public static readonly IReadOnlyList<McpToolDefinition> Tools = new List<McpToolDefinition>
    {
        new(
            "sts2_status",
            "Inspect current Slay the Spire 2 session phase (main menu, multiplayer host lobby, or in-run), connected virtual teammates, available characters, and pending choices.",
            new { type = "object", properties = new { } }
        ),
        new(
            "sts2_teammate_join",
            "Join the active Slay the Spire 2 multiplayer host lobby (new or saved run) as an in-process virtual local teammate controlled by Antigravity.",
            new
            {
                type = "object",
                properties = new
                {
                    name = new { type = "string", description = "Display name for the virtual teammate (default: Antigravity)." },
                    character_id = new { type = "string", description = "Optional character ID or title to pick in StartRunLobby (e.g. IRONCLAD, SILENT, REGENT, NECROBINDER, DEFECT)." },
                    ready = new { type = "boolean", description = "Whether to mark ready immediately after joining (default: true)." },
                    peer_id = new { type = "integer", description = "Optional explicit ulong peer ID (useful when rejoining a specific saved run slot)." }
                }
            }
        ),
        new(
            "sts2_teammate_lobby_action",
            "Change character, toggle ready state, or disconnect a virtual teammate in the multiplayer lobby.",
            new
            {
                type = "object",
                required = new[] { "action" },
                properties = new
                {
                    action = new { type = "string", @enum = new[] { "change_character", "set_ready", "leave" } },
                    peer_id = new { type = "integer", description = "Virtual teammate peer_id (optional if only one bot)." },
                    character_id = new { type = "string", description = "Required for change_character." },
                    ready = new { type = "boolean", description = "Required for set_ready." }
                }
            }
        ),
        new(
            "sts2_observe",
            "Observe the current Slay the Spire 2 run & combat state from a virtual teammate's perspective. Defaults to compact mode (verbose=false, omitting static relic/potion/power descriptions and old chat history to save context tokens). Pass verbose=true when you need full relic/potion/power text.",
            new
            {
                type = "object",
                properties = new
                {
                    peer_id = new { type = "integer", description = "Virtual teammate peer_id (defaults to first connected bot)." },
                    include_deck = new { type = "boolean", description = "Include full permanent deck list (default: false)." },
                    verbose = new { type = "boolean", description = "Include full relic/potion/power descriptions, empty potion slots, and recent chat history (default: false)." }
                }
            }
        ),
        new(
            "sts2_execute_turn_batch",
            "Execute a sequence of deterministic combat actions in a SINGLE MCP round-trip (play_card, use_potion, discard_potion, end_turn, react, chat) to slash per-turn latency and context usage. Supports inline choice_combat_card_ids on play_card/use_potion for known-pile card selections (e.g. Armaments, Headbutt, Discard/Exhaust) with strict candidate validation and safe fallback. Automatically pauses if combat ends, target dies, or an unhandled PlayerChoice popup appears. When wait_for_next_actionable_ms > 0 and end_turn is included, waits for enemy turn + next round hand draw before returning.",
            new
            {
                type = "object",
                required = new[] { "actions" },
                properties = new
                {
                    peer_id = new { type = "integer" },
                    actions = new
                    {
                        type = "array",
                        description = "Ordered list of actions to execute sequentially.",
                        items = new
                        {
                            type = "object",
                            required = new[] { "type" },
                            properties = new
                            {
                                type = new { type = "string", @enum = new[] { "play_card", "use_potion", "discard_potion", "end_turn", "react", "chat" } },
                                combat_card_id = new { type = "integer", description = "For play_card (preferred)." },
                                hand_index = new { type = "integer", description = "For play_card fallback." },
                                target_combat_id = new { type = "integer", description = "Target creature combat_id for play_card / use_potion." },
                                choice_combat_card_ids = new { type = "array", items = new { type = "integer" }, description = "Optional pre-selected combat_card_id(s) for known-pile choices triggered by this play_card/use_potion (e.g. Armaments hand upgrade, Headbutt discard pile). Validated against actual candidates; safely pauses batch if mismatched." },
                                slot_index = new { type = "integer", description = "0-based potion slot for use_potion / discard_potion." },
                                target_player_id = new { type = "integer", description = "Target ally peer_id for use_potion." },
                                undo = new { type = "boolean", description = "For end_turn (default: false)." },
                                reaction = new { type = "string", description = "For react (e.g. ThumbUp, Heart, Skull, Exclamation)." },
                                x = new { type = "number" },
                                y = new { type = "number" },
                                message = new { type = "string", description = "For chat (in-game floating chatbox message)." },
                                tag = new { type = "string", description = "Optional short tag for chat." },
                                auto_expand = new { type = "boolean", description = "Optional auto_expand for chat." }
                            }
                        }
                    },
                    step_delay_ms = new { type = "integer", description = "Delay between gameplay actions so the queue settles (80..1500, default: 450)." },
                    stop_on_choice = new { type = "boolean", description = "Stop early if an unhandled PlayerChoice popup appears (default: true)." },
                    stop_on_error = new { type = "boolean", description = "Stop early if an action fails (default: true)." },
                    wait_for_next_actionable_ms = new { type = "integer", description = "Optional (0..180000, default: 0). If > 0 and this batch ends the turn, automatically wait until the next actionable state (next turn hand fully drawn, combat ended/rewards, pending choice, or player chat) before returning." }
                }
            }
        ),
        new(
            "sts2_play_card",
            "Have the virtual teammate play a card from hand during combat. Pass combat_card_id (preferred) or hand_index, plus target_combat_id for targeted cards.",
            new
            {
                type = "object",
                properties = new
                {
                    peer_id = new { type = "integer" },
                    combat_card_id = new { type = "integer", description = "Card combat_card_id from sts2_observe." },
                    hand_index = new { type = "integer", description = "0-based hand index fallback." },
                    target_combat_id = new { type = "integer", description = "Target creature combat_id for single-target cards." }
                }
            }
        ),
        new(
            "sts2_end_turn",
            "End (or undo end of) the virtual teammate's combat turn.",
            new
            {
                type = "object",
                properties = new
                {
                    peer_id = new { type = "integer" },
                    undo = new { type = "boolean", description = "Set true to cancel end-turn before all players end." }
                }
            }
        ),
        new(
            "sts2_use_potion",
            "Use or discard a potion in one of the virtual teammate's potion slots.",
            new
            {
                type = "object",
                required = new[] { "slot_index" },
                properties = new
                {
                    peer_id = new { type = "integer" },
                    slot_index = new { type = "integer", description = "0-based potion slot index." },
                    discard = new { type = "boolean", description = "Set true to discard instead of use (default: false)." },
                    target_combat_id = new { type = "integer", description = "Target enemy/creature combat_id." },
                    target_player_id = new { type = "integer", description = "Target ally peer_id when throwing a potion at an ally." }
                }
            }
        ),
        new(
            "sts2_map_vote",
            "Vote for a map coordinate (col, row) or vote to proceed to the next act.",
            new
            {
                type = "object",
                properties = new
                {
                    peer_id = new { type = "integer" },
                    col = new { type = "integer" },
                    row = new { type = "integer" },
                    next_act = new { type = "boolean", description = "Set true to vote to advance to the next Act instead of choosing a map coordinate." }
                }
            }
        ),
        new(
            "sts2_room_action",
            "Perform a non-combat room action for the virtual teammate: event option, rest site option/skip, shop purchase, claim_rewards (1-shot batch claim gold/relic/potion + pick/skip card), reward select/skip, or treasure relic pick.",
            new
            {
                type = "object",
                required = new[] { "kind" },
                properties = new
                {
                    peer_id = new { type = "integer" },
                    kind = new
                    {
                        type = "string",
                        @enum = new[] { "event_option", "rest_option", "rest_skip", "shop_buy", "claim_rewards", "reward_select", "reward_skip", "treasure_pick" }
                    },
                    option_index = new { type = "integer", description = "Used by event_option and rest_option." },
                    entry_id = new { type = "integer", description = "Merchant entry id for shop_buy." },
                    set_id = new { type = "integer", description = "RewardsSet id for claim_rewards / reward_select / reward_skip (optional for claim_rewards, defaults to top active set)." },
                    reward_index = new { type = "integer", description = "Reward index for reward_select." },
                    reward_indexes = new { type = "array", items = new { type = "integer" }, description = "For claim_rewards: ordered reward indexes to claim (omit to auto-claim gold, relic, potion if slot free, and card if card_index is set)." },
                    card_index = new { type = "integer", description = "Optional 0-based card index to pick when opening a CardReward in claim_rewards / reward_select (-1 to skip taking a card)." },
                    skip_remaining = new { type = "boolean", description = "For claim_rewards: call reward_skip afterwards to dismiss unclaimed rewards like unwanted potions (default: false)." },
                    relic_index = new { type = "integer", description = "Relic index for treasure_pick (omit or null to skip)." }
                }
            }
        ),
        new(
            "sts2_answer_choice",
            "Answer a pending async PlayerChoice prompt targeting the virtual teammate (e.g. discard/exhaust/upgrade/discover card selection).",
            new
            {
                type = "object",
                required = new[] { "choice_id", "choice_type" },
                properties = new
                {
                    peer_id = new { type = "integer" },
                    choice_id = new { type = "integer", description = "choice_id from pending_choices in sts2_observe." },
                    choice_type = new { type = "string", @enum = new[] { "combat_cards", "canonical_cards", "deck_cards", "indexes", "player_id" } },
                    combat_card_ids = new { type = "array", items = new { type = "integer" } },
                    canonical_card_ids = new { type = "array", items = new { type = "string" } },
                    indexes = new { type = "array", items = new { type = "integer" }, description = "0-based candidate index(es) to pick (pass [] explicitly only to skip a cancelable choice)." },
                    index = new { type = "integer", description = "Single 0-based index alias for indexes: [index]." },
                    selected_player_id = new { type = "integer" },
                    resume_action_id = new { type = "integer", description = "Optional action_id override to resume." }
                }
            }
        ),
        new(
            "sts2_react",
            "Send an in-game multiplayer reaction emote from the virtual teammate (Exclamation, Skull, ThumbDown, SadSlime, QuestionMark, Heart, ThumbUp, HappyCultist).",
            new
            {
                type = "object",
                required = new[] { "reaction" },
                properties = new
                {
                    peer_id = new { type = "integer" },
                    reaction = new { type = "string" },
                    x = new { type = "number", description = "Normalized screen X (0..1, default 0.5)." },
                    y = new { type = "number", description = "Normalized screen Y (0..1, default 0.5)." }
                }
            }
        ),
        new(
            "sts2_wait_for_change",
            "Long-poll until an actionable game state change occurs OR the player sends a message in the in-game floating chat overlay. By default (wait_until_actionable=true), skips transient empty-hand combat_began frames, enemy-turn animations, post-end-turn waits, and None room transitions so you wake up directly with a full playable hand or non-combat decision.",
            new
            {
                type = "object",
                properties = new
                {
                    since_generation = new { type = "integer", description = "Last observed state_generation." },
                    timeout_ms = new { type = "integer", description = "Max wait time in ms (100..300000, default 30000)." },
                    peer_id = new { type = "integer" },
                    verbose = new { type = "boolean", description = "Include full relic/potion/power descriptions in returned observation (default: false)." },
                    wait_until_actionable = new { type = "boolean", description = "Skip non-actionable transient states like empty-hand combat start or enemy turn animations (default: true)." }
                }
            }
        ),
        new(
            "sts2_chat_send",
            "Send a real-time chat message directly to the player's in-game floating Antigravity chat window so the player can communicate with you without Alt-Tabbing out of Slay the Spire 2.",
            new
            {
                type = "object",
                required = new[] { "message" },
                properties = new
                {
                    message = new { type = "string", description = "Chat message text to display in the in-game floating chat window." },
                    sender = new { type = "string", description = "Optional sender display name (defaults to configured teammate name)." },
                    tag = new { type = "string", description = "Optional short tag badge (e.g. 策略, 提醒, 回复)." },
                    auto_expand = new { type = "boolean", description = "If true, automatically expands the floating chat window if currently minimized (default: false)." }
                }
            }
        ),
        new(
            "sts2_chat_read",
            "Read recent or unread messages from the in-game floating chat window.",
            new
            {
                type = "object",
                properties = new
                {
                    since_id = new { type = "integer", description = "Only return messages with id > since_id (default: 0)." },
                    only_unread = new { type = "boolean", description = "Only return unread player messages (default: false)." },
                    mark_read = new { type = "boolean", description = "Mark returned player messages as read so the player sees a read receipt (default: true)." },
                    limit = new { type = "integer", description = "Maximum messages to return (1..100, default: 30)." },
                    include_system = new { type = "boolean", description = "Include system action logs (default: false)." }
                }
            }
        ),
        new(
            "sts2_claim_session",
            "Claim primary controller ownership for this Antigravity conversation so no other conversation competes for in-game chat or actions.",
            new { type = "object", properties = new { } }
        ),
        new(
            "sts2_inspect_mods",
            "Inspect all currently loaded Slay the Spire 2 mods (manifests, gameplay flags, sources) and any dynamically registered MCP extension tools/state contributors.",
            new { type = "object", properties = new { } }
        )
    };

    private static readonly HashSet<string> ReadOnlyTools = new(StringComparer.Ordinal)
    {
        "sts2_status",
        "sts2_observe",
        "sts2_inspect_mods",
        "sts2_claim_session"
    };

    public static IReadOnlyList<McpToolDefinition> GetAllTools()
    {
        var ext = McpExtensionRegistry.GetExtensionToolDefinitions();
        if (ext.Count == 0)
            return Tools;

        var combined = new List<McpToolDefinition>(Tools.Count + ext.Count);
        combined.AddRange(Tools);
        combined.AddRange(ext);
        return combined;
    }

    public static async Task<object> ExecuteAsync(string toolName, JsonElement args, string? sessionId = null)
    {
        var server = ModEntry.Server;

        if (toolName == "sts2_claim_session")
        {
            string claimed = server?.ClaimPrimarySession(sessionId, "手动接管") ?? (sessionId ?? "local");
            return new
            {
                ok = true,
                primary_session = McpHttpServer.FormatShortSessionId(claimed),
                note = "This conversation is now the active primary controller for Sts2McpTeammate."
            };
        }

        // Enforce single primary controller for mutating actions & chat-consuming waits.
        if (server != null && !ReadOnlyTools.Contains(toolName) && !server.IsPrimaryOrUnassigned(sessionId))
        {
            bool isNonMutatingChatRead = toolName == "sts2_chat_read" && (GetBool(args, "mark_read") == false);
            if (!isNonMutatingChatRead)
            {
                string primaryShort = McpHttpServer.FormatShortSessionId(server.PrimarySessionId) ?? "unknown";
                if (toolName == "sts2_wait_for_change")
                {
                    return new
                    {
                        changed = false,
                        superseded_by_session = true,
                        primary_session = primaryShort,
                        note = $"Another Antigravity conversation ({primaryShort}) is currently the primary controller. Stop polling or call sts2_claim_session if the user explicitly wants this conversation to take over."
                    };
                }

                throw new InvalidOperationException(
                    $"Session lock active: another Antigravity conversation ({primaryShort}) currently controls the teammate. Call sts2_claim_session if you intend to take over.");
            }
        }

        if (McpExtensionRegistry.TryGetTool(toolName, out var extTool) && extTool != null)
        {
            return await extTool.Handler(args).ConfigureAwait(false);
        }

        if (toolName == "sts2_chat_send")
        {
            string message = RequireString(args, "message");
            string? sender = GetString(args, "sender");
            string? tag = GetString(args, "tag");
            bool autoExpand = GetBool(args, "auto_expand") ?? false;
            var entry = TeammateChatHub.Instance.AddAssistantMessage(message, sender, tag, autoExpand);
            return new
            {
                ok = true,
                message = TeammateChatHub.SerializeEntry(entry)
            };
        }

        if (toolName == "sts2_chat_read")
        {
            long sinceId = GetLong(args, "since_id") ?? 0;
            bool onlyUnread = GetBool(args, "only_unread") ?? false;
            bool markRead = GetBool(args, "mark_read") ?? true;
            int limit = GetInt(args, "limit") ?? 30;
            bool includeSystem = GetBool(args, "include_system") ?? false;
            var msgs = TeammateChatHub.Instance.ReadMessages(sinceId, onlyUnread, markRead, limit, includeSystem);
            return new
            {
                ok = true,
                count = msgs.Count,
                messages = msgs.Select(TeammateChatHub.SerializeEntry).ToList()
            };
        }

        if (toolName == "sts2_execute_turn_batch")
        {
            return await ExecuteTurnBatchAsync(args, sessionId).ConfigureAwait(false);
        }

        if (toolName == "sts2_room_action")
        {
            string roomKind = GetString(args, "kind") ?? "";
            if (roomKind == "claim_rewards" || roomKind == "reward_select")
            {
                return await ExecuteRoomRewardActionAsync(roomKind, args).ConfigureAwait(false);
            }

            if (roomKind is "event_option" or "rest_option" or "rest_skip" or "treasure_pick" or "reward_skip")
            {
                return await ExecuteRoomActionWithAutoVoteAsync(roomKind, args).ConfigureAwait(false);
            }
        }

        if (toolName == "sts2_wait_for_change")
        {
            var mgr = VirtualTeammateManager.Instance;
            long since = GetLong(args, "since_generation") ?? mgr.StateGeneration;
            int timeoutMs = Math.Clamp((int)(GetLong(args, "timeout_ms") ?? 30000), 100, 300000);
            ulong? waitPeerId = GetULong(args, "peer_id");
            bool verbose = GetBool(args, "verbose") ?? false;
            bool waitUntilActionable = GetBool(args, "wait_until_actionable") ?? true;

            return await WaitForChangeCoreAsync(
                sinceGeneration: since,
                timeoutMs: timeoutMs,
                peerId: waitPeerId,
                verbose: verbose,
                waitUntilActionable: waitUntilActionable,
                minNextCombatRound: null,
                sessionId: sessionId).ConfigureAwait(false);
        }

        return await MainThreadDispatcher.RunAsync<object>(() => ExecuteOnMainThread(toolName, args)).ConfigureAwait(false);
    }

    private static object ExecuteOnMainThread(string toolName, JsonElement args)
    {
        var mgr = VirtualTeammateManager.Instance;

        switch (toolName)
        {
            case "sts2_status":
                return StateObserver.BuildStatus();

            case "sts2_inspect_mods":
                return StateObserver.BuildLoadedModsReport();

            case "sts2_teammate_join":
            {
                string? name = GetString(args, "name");
                string? charId = GetString(args, "character_id");
                bool ready = GetBool(args, "ready") ?? true;
                ulong? peerId = GetULong(args, "peer_id");

                var bot = mgr.SpawnTeammate(name, charId, ready, peerId);
                TeammateChatHub.Instance.AddSystemLog($"队友 {bot.Name} 正在加入房间{(string.IsNullOrEmpty(bot.DesiredCharacterId) ? "" : $"（{bot.DesiredCharacterId}）")}…");
                return new
                {
                    ok = true,
                    peer_id = bot.PeerId,
                    name = bot.Name,
                    desired_character = bot.DesiredCharacterId,
                    desired_ready = bot.DesiredReady,
                    note = "Handshake and lobby join have been dispatched. Call sts2_status shortly to confirm lobby slot."
                };
            }

            case "sts2_teammate_lobby_action":
            {
                string action = RequireString(args, "action");
                ulong peerId = mgr.ResolveDefaultPeerId(GetULong(args, "peer_id"));
                switch (action)
                {
                    case "change_character":
                        mgr.LobbyChangeCharacter(peerId, RequireString(args, "character_id"));
                        return new { ok = true, peer_id = peerId, action };
                    case "set_ready":
                        mgr.LobbySetReady(peerId, GetBool(args, "ready") ?? true);
                        return new { ok = true, peer_id = peerId, action };
                    case "leave":
                        mgr.RemoveTeammate(peerId);
                        return new { ok = true, peer_id = peerId, action };
                    default:
                        throw new ArgumentException($"Unsupported lobby action '{action}'.");
                }
            }

            case "sts2_observe":
            {
                ulong? peerId = GetULong(args, "peer_id");
                bool includeDeck = GetBool(args, "include_deck") ?? false;
                bool verbose = GetBool(args, "verbose") ?? false;
                return StateObserver.BuildObservation(peerId, includeDeck, verbose);
            }

            case "sts2_play_card":
            {
                ulong peerId = mgr.ResolveDefaultPeerId(GetULong(args, "peer_id"));
                uint? combatCardId = GetUInt(args, "combat_card_id");
                int? handIndex = GetInt(args, "hand_index");
                uint? targetCombatId = GetUInt(args, "target_combat_id");
                if (!combatCardId.HasValue && !handIndex.HasValue)
                    throw new ArgumentException("Provide either combat_card_id or hand_index.");

                mgr.PlayCard(peerId, combatCardId, handIndex, targetCombatId);
                TeammateChatHub.Instance.AddSystemLog($"出牌：{(combatCardId.HasValue ? $"card#{combatCardId}" : $"手牌[{handIndex}]")}{(targetCombatId.HasValue ? $" → 目标#{targetCombatId}" : "")}");
                return new { ok = true, peer_id = peerId, combat_card_id = combatCardId, hand_index = handIndex, target_combat_id = targetCombatId };
            }

            case "sts2_end_turn":
            {
                ulong peerId = mgr.ResolveDefaultPeerId(GetULong(args, "peer_id"));
                bool undo = GetBool(args, "undo") ?? false;
                mgr.EndTurn(peerId, undo);
                TeammateChatHub.Instance.AddSystemLog(undo ? "取消了结束回合。" : "已结束本回合。");
                return new { ok = true, peer_id = peerId, undo };
            }

            case "sts2_use_potion":
            {
                ulong peerId = mgr.ResolveDefaultPeerId(GetULong(args, "peer_id"));
                uint slotIndex = GetUInt(args, "slot_index") ?? throw new ArgumentException("slot_index is required.");
                bool discard = GetBool(args, "discard") ?? false;
                uint? targetCombatId = GetUInt(args, "target_combat_id");
                ulong? targetPlayerId = GetULong(args, "target_player_id");
                mgr.UseOrDiscardPotion(peerId, slotIndex, discard, targetCombatId, targetPlayerId);
                TeammateChatHub.Instance.AddSystemLog(discard ? $"丢弃了 {slotIndex + 1} 号药水。" : $"使用了 {slotIndex + 1} 号药水。");
                return new { ok = true, peer_id = peerId, slot_index = slotIndex, discard };
            }

            case "sts2_map_vote":
            {
                ulong peerId = mgr.ResolveDefaultPeerId(GetULong(args, "peer_id"));
                if (GetBool(args, "next_act") == true)
                {
                    mgr.VoteNextAct(peerId);
                    TeammateChatHub.Instance.AddSystemLog("投票前往下一幕。");
                    return new { ok = true, peer_id = peerId, next_act = true };
                }

                int col = GetInt(args, "col") ?? throw new ArgumentException("col is required unless next_act is true.");
                int row = GetInt(args, "row") ?? throw new ArgumentException("row is required unless next_act is true.");
                mgr.VoteMapCoord(peerId, col, row);
                TeammateChatHub.Instance.AddSystemLog($"地图路线投票：({col}, {row})");
                return new { ok = true, peer_id = peerId, col, row };
            }

            case "sts2_room_action":
            {
                ulong peerId = mgr.ResolveDefaultPeerId(GetULong(args, "peer_id"));
                string kind = RequireString(args, "kind");
                switch (kind)
                {
                    case "event_option":
                        mgr.ChooseEventOption(peerId, GetUInt(args, "option_index") ?? throw new ArgumentException("option_index is required."));
                        break;
                    case "rest_option":
                        mgr.ChooseRestSiteOption(peerId, GetUInt(args, "option_index") ?? throw new ArgumentException("option_index is required."));
                        break;
                    case "rest_skip":
                        mgr.SkipRestSite(peerId);
                        break;
                    case "shop_buy":
                        mgr.PurchaseShopEntry(peerId, GetUInt(args, "entry_id") ?? throw new ArgumentException("entry_id is required."));
                        break;
                    case "reward_select":
                        mgr.SelectReward(
                            peerId,
                            GetInt(args, "set_id") ?? throw new ArgumentException("set_id is required."),
                            GetInt(args, "reward_index") ?? throw new ArgumentException("reward_index is required."));
                        break;
                    case "reward_skip":
                        mgr.SkipRewardSet(peerId, GetInt(args, "set_id") ?? throw new ArgumentException("set_id is required."));
                        break;
                    case "treasure_pick":
                        mgr.PickTreasureRelic(peerId, GetInt(args, "relic_index"));
                        break;
                    default:
                        throw new ArgumentException($"Unknown room action kind '{kind}'.");
                }
                return new { ok = true, peer_id = peerId, kind };
            }

            case "sts2_answer_choice":
            {
                ulong peerId = mgr.ResolveDefaultPeerId(GetULong(args, "peer_id"));
                uint choiceId = GetUInt(args, "choice_id") ?? throw new ArgumentException("choice_id is required.");
                string choiceType = RequireString(args, "choice_type");
                var combatCardIds = GetUIntList(args, "combat_card_ids");
                if (combatCardIds == null && GetUInt(args, "combat_card_id") is uint singleCid)
                    combatCardIds = new List<uint> { singleCid };
                var canonicalCardIds = GetStringList(args, "canonical_card_ids");
                if (canonicalCardIds == null && GetString(args, "canonical_card_id") is string singleCanonical)
                    canonicalCardIds = new List<string> { singleCanonical };
                var indexes = GetIntList(args, "indexes");
                if (indexes == null && GetInt(args, "index") is int singleIdx)
                    indexes = new List<int> { singleIdx };
                ulong? selectedPlayerId = GetULong(args, "selected_player_id");
                uint? resumeActionId = GetUInt(args, "resume_action_id");

                mgr.AnswerPlayerChoice(peerId, choiceId, choiceType, combatCardIds, canonicalCardIds, indexes, selectedPlayerId, resumeActionId);
                return new { ok = true, peer_id = peerId, choice_id = choiceId, choice_type = choiceType, indexes, combat_card_ids = combatCardIds };
            }

            case "sts2_react":
            {
                ulong peerId = mgr.ResolveDefaultPeerId(GetULong(args, "peer_id"));
                string reaction = RequireString(args, "reaction");
                float x = (float)(GetDouble(args, "x") ?? 0.5);
                float y = (float)(GetDouble(args, "y") ?? 0.5);
                mgr.SendReaction(peerId, reaction, x, y);
                return new { ok = true, peer_id = peerId, reaction };
            }

            default:
                throw new ArgumentException($"Unknown tool '{toolName}'.");
        }
    }

    private sealed record WaitReadiness(
        bool IsActionable,
        bool IsTransient,
        bool InCombat,
        int CombatRound,
        int HandCount,
        int PendingChoices);

    private static WaitReadiness EvaluateWaitReadinessOnMainThread(ulong? requestedPeerId)
    {
        try
        {
            var mgr = VirtualTeammateManager.Instance;
            var runMgr = RunManager.Instance;
            var runState = VirtualTeammateManager.GetCurrentRunState();

            if (runState == null || runMgr?.IsInProgress != true)
            {
                bool startingRun = string.Equals(mgr.LastChangeReason, "msg:LobbyBeginRunMessage", StringComparison.Ordinal)
                    || string.Equals(mgr.LastChangeReason, "msg:LobbyBeginLoadedRunMessage", StringComparison.Ordinal);
                return new WaitReadiness(
                    IsActionable: !startingRun,
                    IsTransient: startingRun,
                    InCombat: false,
                    CombatRound: 0,
                    HandCount: 0,
                    PendingChoices: 0);
            }

            ulong peerId = requestedPeerId ?? (mgr.GetBots().FirstOrDefault()?.PeerId ?? runMgr.NetService.NetId);
            int pendingCount = PlayerChoiceTracker.Instance.GetPendingForPeer(peerId).Count;
            if (pendingCount > 0)
            {
                var crPend = runState.CurrentRoom as CombatRoom;
                return new WaitReadiness(
                    IsActionable: true,
                    IsTransient: false,
                    InCombat: CombatManager.Instance?.IsInProgress == true && crPend?.CombatState != null,
                    CombatRound: crPend?.CombatState?.RoundNumber ?? 0,
                    HandCount: runState.GetPlayer(peerId)?.PlayerCombatState?.Hand?.Cards?.Count ?? 0,
                    PendingChoices: pendingCount);
            }

            var room = runState.CurrentRoom;
            if (room == null)
            {
                return new WaitReadiness(
                    IsActionable: false,
                    IsTransient: true,
                    InCombat: false,
                    CombatRound: 0,
                    HandCount: 0,
                    PendingChoices: 0);
            }

            var combatRoom = room as CombatRoom;
            var combatState = combatRoom?.CombatState;
            bool inCombat = CombatManager.Instance?.IsInProgress == true && combatState != null;
            if (!inCombat)
            {
                return new WaitReadiness(
                    IsActionable: true,
                    IsTransient: false,
                    InCombat: false,
                    CombatRound: 0,
                    HandCount: 0,
                    PendingChoices: 0);
            }

            var botPlayer = runState.GetPlayer(peerId);
            int round = combatState!.RoundNumber;
            int handCount = botPlayer?.PlayerCombatState?.Hand?.Cards?.Count ?? 0;
            int energy = botPlayer?.PlayerCombatState?.Energy ?? 0;
            bool isAlive = botPlayer?.Creature?.IsAlive ?? true;
            bool isPlayerSide = combatState.CurrentSide == CombatSide.Player;
            bool endedTurn = botPlayer != null && CombatManager.Instance!.IsPlayerReadyToEndTurn(botPlayer);

            if (!isAlive)
            {
                return new WaitReadiness(false, false, true, round, handCount, 0);
            }

            if (!isPlayerSide || endedTurn)
            {
                return new WaitReadiness(false, false, true, round, handCount, 0);
            }

            // Player turn started, but opening hand / energy has not finished drawing yet.
            if (handCount == 0 && energy == 0)
            {
                return new WaitReadiness(false, true, true, round, handCount, 0);
            }

            return new WaitReadiness(true, false, true, round, handCount, 0);
        }
        catch
        {
            return new WaitReadiness(false, true, false, 0, 0, 0);
        }
    }

    private static async Task<object> SafeBuildObservationAsync(ulong? peerId, bool includeDeck, bool verbose)
    {
        Exception? lastErr = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return await MainThreadDispatcher.RunAsync(() => StateObserver.BuildObservation(peerId, includeDeck, verbose)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException || ex is InvalidOperationException || ex is NullReferenceException)
            {
                lastErr = ex;
                await Task.Delay(150).ConfigureAwait(false);
            }
        }
        throw lastErr!;
    }

    private static async Task<object> WaitForChangeCoreAsync(
        long sinceGeneration,
        int timeoutMs,
        ulong? peerId,
        bool verbose,
        bool waitUntilActionable,
        int? minNextCombatRound,
        string? sessionId)
    {
        var mgr = VirtualTeammateManager.Instance;
        var server = ModEntry.Server;
        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(Math.Clamp(timeoutMs, 100, 300000));

        var immediateUnread = TeammateChatHub.Instance.GetUnreadPlayerMessages(markRead: true);
        if (immediateUnread.Count > 0)
        {
            var immediateObs = await SafeBuildObservationAsync(peerId, includeDeck: false, verbose: verbose).ConfigureAwait(false);
            return new
            {
                changed = true,
                superseded_by_session = false,
                chat_wake = true,
                wake_reason = "player_chat",
                state_generation = mgr.StateGeneration,
                unread_chat_messages = immediateUnread.Select(TeammateChatHub.SerializeEntry).ToList(),
                observation = immediateObs
            };
        }

        long cursorGen = sinceGeneration;
        bool sawAnyChange = false;

        server?.EnterWaitForChange();
        try
        {
            while (true)
            {
                int remainingMs = (int)(deadline - DateTimeOffset.UtcNow).TotalMilliseconds;
                if (remainingMs <= 0)
                    break;

                WaitReadiness? preState = null;
                if (waitUntilActionable)
                {
                    preState = await MainThreadDispatcher.RunAsync(() => EvaluateWaitReadinessOnMainThread(peerId)).ConfigureAwait(false);
                    if (preState.PendingChoices > 0)
                    {
                        sawAnyChange = true;
                        break;
                    }
                    if (minNextCombatRound.HasValue && preState.IsActionable)
                    {
                        bool advancedToNextTurnOrExited = !preState.InCombat || preState.CombatRound > minNextCombatRound.Value;
                        if (advancedToNextTurnOrExited)
                        {
                            sawAnyChange = true;
                            break;
                        }
                    }
                }

                int stepTimeout = (preState?.IsTransient == true || minNextCombatRound.HasValue)
                    ? Math.Min(remainingMs, 350)
                    : remainingMs;

                long newGen = await mgr.WaitForStateChangeAsync(cursorGen, Math.Max(50, stepTimeout)).ConfigureAwait(false);
                if (newGen > cursorGen)
                {
                    sawAnyChange = true;
                    cursorGen = newGen;
                }

                if (server != null && !server.IsPrimaryOrUnassigned(sessionId))
                {
                    string primaryShort = McpHttpServer.FormatShortSessionId(server.PrimarySessionId) ?? "unknown";
                    return new
                    {
                        changed = false,
                        superseded_by_session = true,
                        primary_session = primaryShort,
                        wake_reason = "session_superseded",
                        note = $"Control was transferred to another Antigravity conversation ({primaryShort}). Stop polling unless asked to reclaim."
                    };
                }

                if (TeammateChatHub.Instance.HasUnreadPlayerMessages)
                {
                    sawAnyChange = true;
                    break;
                }

                if (!waitUntilActionable)
                {
                    if (sawAnyChange)
                        break;
                    continue;
                }

                var ready = await MainThreadDispatcher.RunAsync(() => EvaluateWaitReadinessOnMainThread(peerId)).ConfigureAwait(false);
                if (ready.PendingChoices > 0)
                {
                    sawAnyChange = true;
                    break;
                }

                if (!ready.IsActionable)
                    continue;

                if (minNextCombatRound.HasValue && ready.InCombat && ready.CombatRound <= minNextCombatRound.Value)
                    continue;

                // If combat hand just appeared, let the opening draw settle briefly (up to ~500ms) so we return the full hand.
                if (ready.InCombat && ready.HandCount > 0)
                {
                    int prevHand = ready.HandCount;
                    for (int settle = 0; settle < 2; settle++)
                    {
                        int remSettle = (int)(deadline - DateTimeOffset.UtcNow).TotalMilliseconds;
                        if (remSettle < 180) break;
                        await Task.Delay(240).ConfigureAwait(false);
                        if (TeammateChatHub.Instance.HasUnreadPlayerMessages) break;
                        var nextReady = await MainThreadDispatcher.RunAsync(() => EvaluateWaitReadinessOnMainThread(peerId)).ConfigureAwait(false);
                        if (nextReady.PendingChoices > 0 || !nextReady.InCombat || nextReady.HandCount <= prevHand)
                            break;
                        prevHand = nextReady.HandCount;
                    }
                }

                if (sawAnyChange || minNextCombatRound.HasValue)
                    break;
            }
        }
        finally
        {
            server?.ExitWaitForChange();
        }

        if (server != null && !server.IsPrimaryOrUnassigned(sessionId))
        {
            string primaryShort = McpHttpServer.FormatShortSessionId(server.PrimarySessionId) ?? "unknown";
            return new
            {
                changed = false,
                superseded_by_session = true,
                primary_session = primaryShort,
                wake_reason = "session_superseded",
                note = $"Control was transferred to another Antigravity conversation ({primaryShort}). Stop polling unless asked to reclaim."
            };
        }

        var unreadAfter = TeammateChatHub.Instance.GetUnreadPlayerMessages(markRead: true);
        var obs = await SafeBuildObservationAsync(peerId, includeDeck: false, verbose: verbose).ConfigureAwait(false);
        long finalGen = mgr.StateGeneration;
        return new
        {
            changed = finalGen > sinceGeneration || sawAnyChange || unreadAfter.Count > 0,
            superseded_by_session = false,
            chat_wake = unreadAfter.Count > 0 || string.Equals(mgr.LastChangeReason, "player_chat", StringComparison.Ordinal),
            wake_reason = unreadAfter.Count > 0 ? "player_chat" : mgr.LastChangeReason,
            state_generation = finalGen,
            unread_chat_messages = unreadAfter.Select(TeammateChatHub.SerializeEntry).ToList(),
            observation = obs
        };
    }

    private static async Task<PendingBotChoice?> WaitForNewPendingChoiceAsync(
        ulong peerId,
        HashSet<uint> existingChoiceIds,
        long sinceGen,
        int maxWaitMs,
        bool stopIfCombatEnded,
        bool stopIfNotPausedAfterMs = false,
        int notPausedThresholdMs = 650)
    {
        var mgr = VirtualTeammateManager.Instance;
        var startedUtc = DateTimeOffset.UtcNow;
        var deadline = startedUtc.AddMilliseconds(Math.Clamp(maxWaitMs, 100, 5000));
        long cursorGen = sinceGen;

        while (true)
        {
            var snap = await MainThreadDispatcher.RunAsync(() =>
            {
                bool inCombat = CombatManager.Instance?.IsInProgress == true;
                var newChoice = PlayerChoiceTracker.Instance
                    .GetPendingForPeer(peerId)
                    .FirstOrDefault(p => !existingChoiceIds.Contains(p.ChoiceId));
                uint? pausedId = PlayerChoiceTracker.Instance.GetPausedActionId(peerId);
                return (inCombat, newChoice, pausedId);
            }).ConfigureAwait(false);

            if (snap.newChoice != null)
                return snap.newChoice;

            if (stopIfCombatEnded && !snap.inCombat)
                return null;

            double elapsedMs = (DateTimeOffset.UtcNow - startedUtc).TotalMilliseconds;
            if (stopIfNotPausedAfterMs && elapsedMs >= notPausedThresholdMs && !snap.pausedId.HasValue && mgr.StateGeneration > sinceGen)
                return null;

            int remainingMs = (int)(deadline - DateTimeOffset.UtcNow).TotalMilliseconds;
            if (remainingMs <= 0)
                return null;

            long nextGen = await mgr.WaitForStateChangeAsync(cursorGen, Math.Min(remainingMs, 110)).ConfigureAwait(false);
            if (nextGen > cursorGen)
                cursorGen = nextGen;
        }
    }

    private static async Task<object> ExecuteRoomActionWithAutoVoteAsync(string kind, JsonElement args)
    {
        var mgr = VirtualTeammateManager.Instance;
        ulong peerId = await MainThreadDispatcher.RunAsync(() =>
        {
            ulong pid = mgr.ResolveDefaultPeerId(GetULong(args, "peer_id"));
            switch (kind)
            {
                case "event_option":
                    mgr.ChooseEventOption(pid, GetUInt(args, "option_index") ?? throw new ArgumentException("option_index is required."));
                    break;
                case "rest_option":
                    mgr.ChooseRestSiteOption(pid, GetUInt(args, "option_index") ?? throw new ArgumentException("option_index is required."));
                    break;
                case "rest_skip":
                    mgr.SkipRestSite(pid);
                    break;
                case "reward_skip":
                    mgr.SkipRewardSet(pid, GetInt(args, "set_id") ?? throw new ArgumentException("set_id is required."));
                    break;
                case "treasure_pick":
                    mgr.PickTreasureRelic(pid, GetInt(args, "relic_index"));
                    break;
                default:
                    throw new ArgumentException($"Unsupported room action kind '{kind}'.");
            }
            return pid;
        }).ConfigureAwait(false);

        await Task.Delay(150).ConfigureAwait(false);

        var autoVote = await MainThreadDispatcher.RunAsync(() =>
        {
            bool votedSingle = mgr.TryAutoVoteSinglePath(peerId, kind, out var coord);
            bool votedNextAct = !votedSingle && mgr.TryAutoVoteNextAct(peerId, kind);
            return (votedSingle, coord, votedNextAct);
        }).ConfigureAwait(false);

        return new
        {
            ok = true,
            peer_id = peerId,
            kind,
            auto_voted_single_path = autoVote.votedSingle && autoVote.coord.HasValue
                ? new { col = autoVote.coord.Value.col, row = autoVote.coord.Value.row }
                : null,
            auto_voted_next_act = autoVote.votedNextAct ? (bool?)true : null,
            state_generation = mgr.StateGeneration
        };
    }

    private static async Task<object> ExecuteRoomRewardActionAsync(string kind, JsonElement args)
    {
        var mgr = VirtualTeammateManager.Instance;
        ulong? requestedPeer = GetULong(args, "peer_id");
        int? requestedSetId = GetInt(args, "set_id");
        int? cardIndex = GetInt(args, "card_index");
        bool skipRemaining = GetBool(args, "skip_remaining") ?? false;

        ulong peerId = await MainThreadDispatcher.RunAsync(() => mgr.ResolveDefaultPeerId(requestedPeer)).ConfigureAwait(false);

        if (kind == "reward_select")
        {
            int setId = requestedSetId ?? throw new ArgumentException("set_id is required.");
            int rewardIndex = GetInt(args, "reward_index") ?? throw new ArgumentException("reward_index is required.");

            var prep = await MainThreadDispatcher.RunAsync(() =>
            {
                var setSnap = StateObserver.InspectRewardSet(peerId, setId);
                var entry = setSnap?.Entries.FirstOrDefault(e => e.Index == rewardIndex);
                bool isCard = entry?.IsCardReward ?? false;
                var existing = new HashSet<uint>(PlayerChoiceTracker.Instance.GetPendingForPeer(peerId).Select(p => p.ChoiceId));
                long gen = mgr.StateGeneration;
                mgr.SelectReward(peerId, setId, rewardIndex);
                return (isCard, existing, gen);
            }).ConfigureAwait(false);

            if (!prep.isCard)
            {
                await Task.Delay(80).ConfigureAwait(false);
                return new
                {
                    ok = true,
                    peer_id = peerId,
                    kind,
                    set_id = setId,
                    reward_index = rewardIndex,
                    state_generation = mgr.StateGeneration
                };
            }

            var newChoice = await WaitForNewPendingChoiceAsync(
                peerId,
                prep.existing,
                prep.gen,
                maxWaitMs: 1500,
                stopIfCombatEnded: false).ConfigureAwait(false);

            bool cardAnswered = false;
            string? cardPicked = null;
            string? cardWarning = null;

            if (newChoice != null && cardIndex.HasValue)
            {
                if (cardIndex.Value == -1)
                {
                    await MainThreadDispatcher.RunAsync(() =>
                        mgr.AnswerPlayerChoice(peerId, newChoice.ChoiceId, "indexes", null, null, new List<int>(), null, newChoice.ActionId)
                    ).ConfigureAwait(false);
                    cardAnswered = true;
                    cardPicked = "skipped";
                    TeammateChatHub.Instance.AddSystemLog("战后选牌：跳过拿牌。");
                    await Task.Delay(120).ConfigureAwait(false);
                }
                else if (cardIndex.Value >= 0 && cardIndex.Value < newChoice.CandidateCards.Count)
                {
                    var pickedCard = newChoice.CandidateCards[cardIndex.Value];
                    await MainThreadDispatcher.RunAsync(() =>
                        mgr.AnswerPlayerChoice(peerId, newChoice.ChoiceId, "indexes", null, null, new List<int> { cardIndex.Value }, null, newChoice.ActionId)
                    ).ConfigureAwait(false);
                    cardAnswered = true;
                    cardPicked = $"{pickedCard.Title} ({pickedCard.ModelId})";
                    TeammateChatHub.Instance.AddSystemLog($"战后选牌：{pickedCard.Title}");
                    await Task.Delay(120).ConfigureAwait(false);
                }
                else
                {
                    cardWarning = $"card_index {cardIndex.Value} out of range (0..{newChoice.CandidateCards.Count - 1}); left choice pending.";
                }
            }

            var remainingPending = await MainThreadDispatcher.RunAsync(() =>
                PlayerChoiceTracker.Instance.GetPendingForPeer(peerId).Select(StateObserver.SerializePendingChoice).ToList()
            ).ConfigureAwait(false);

            return new
            {
                ok = cardWarning == null,
                peer_id = peerId,
                kind,
                set_id = setId,
                reward_index = rewardIndex,
                card_choice_answered = cardAnswered,
                card_picked = cardPicked,
                warning = cardWarning,
                pending_choices = remainingPending,
                state_generation = mgr.StateGeneration
            };
        }

        // kind == "claim_rewards"
        var requestedIndexes = GetIntList(args, "reward_indexes");
        var setInfo = await MainThreadDispatcher.RunAsync(() => StateObserver.InspectRewardSet(peerId, requestedSetId)).ConfigureAwait(false);
        if (setInfo == null)
            throw new InvalidOperationException(requestedSetId.HasValue
                ? $"No active RewardsSet found with set_id={requestedSetId.Value}."
                : "No active RewardsSet found for virtual teammate.");

        var indexesToClaim = new List<int>();
        if (requestedIndexes != null && requestedIndexes.Count > 0)
        {
            foreach (int idx in requestedIndexes)
            {
                var entry = setInfo.Entries.FirstOrDefault(e => e.Index == idx);
                if (entry != null && !entry.Selected && !indexesToClaim.Contains(idx))
                    indexesToClaim.Add(idx);
            }
        }
        else
        {
            bool potionSlotAvailable = setInfo.HasEmptyPotionSlot;
            foreach (var entry in setInfo.Entries)
            {
                if (entry.Selected) continue;
                if (entry.IsCardReward)
                {
                    if (cardIndex.HasValue)
                        indexesToClaim.Add(entry.Index);
                }
                else if (entry.IsPotionReward)
                {
                    if (potionSlotAvailable)
                    {
                        indexesToClaim.Add(entry.Index);
                        potionSlotAvailable = false;
                    }
                }
                else
                {
                    indexesToClaim.Add(entry.Index);
                }
            }
        }

        var claimed = new List<object>();
        bool anyCardAnswered = false;
        string? pickedSummary = null;
        string? warning = null;

        foreach (int idx in indexesToClaim)
        {
            var entry = setInfo.Entries.First(e => e.Index == idx);
            if (!entry.IsCardReward)
            {
                await MainThreadDispatcher.RunAsync(() => mgr.SelectReward(peerId, setInfo.SetId, idx)).ConfigureAwait(false);
                claimed.Add(new { reward_index = idx, kind = entry.Kind, description = entry.Description, ok = true });
                await Task.Delay(80).ConfigureAwait(false);
                continue;
            }

            var prep = await MainThreadDispatcher.RunAsync(() =>
            {
                var existing = new HashSet<uint>(PlayerChoiceTracker.Instance.GetPendingForPeer(peerId).Select(p => p.ChoiceId));
                long gen = mgr.StateGeneration;
                mgr.SelectReward(peerId, setInfo.SetId, idx);
                return (existing, gen);
            }).ConfigureAwait(false);

            var newChoice = await WaitForNewPendingChoiceAsync(
                peerId,
                prep.existing,
                prep.gen,
                maxWaitMs: 1500,
                stopIfCombatEnded: false).ConfigureAwait(false);

            if (newChoice == null)
            {
                warning = $"Opened CardReward at index {idx}, but no pending choice appeared within 1500ms.";
                claimed.Add(new { reward_index = idx, kind = entry.Kind, ok = false, warning });
                continue;
            }

            if (cardIndex.HasValue && !anyCardAnswered)
            {
                if (cardIndex.Value == -1)
                {
                    await MainThreadDispatcher.RunAsync(() =>
                        mgr.AnswerPlayerChoice(peerId, newChoice.ChoiceId, "indexes", null, null, new List<int>(), null, newChoice.ActionId)
                    ).ConfigureAwait(false);
                    anyCardAnswered = true;
                    pickedSummary = "skipped";
                    claimed.Add(new { reward_index = idx, kind = entry.Kind, ok = true, card_picked = "skipped" });
                    await Task.Delay(120).ConfigureAwait(false);
                }
                else if (cardIndex.Value >= 0 && cardIndex.Value < newChoice.CandidateCards.Count)
                {
                    var picked = newChoice.CandidateCards[cardIndex.Value];
                    await MainThreadDispatcher.RunAsync(() =>
                        mgr.AnswerPlayerChoice(peerId, newChoice.ChoiceId, "indexes", null, null, new List<int> { cardIndex.Value }, null, newChoice.ActionId)
                    ).ConfigureAwait(false);
                    anyCardAnswered = true;
                    pickedSummary = $"{picked.Title} ({picked.ModelId})";
                    claimed.Add(new { reward_index = idx, kind = entry.Kind, ok = true, card_index = cardIndex.Value, card_picked = pickedSummary });
                    await Task.Delay(120).ConfigureAwait(false);
                }
                else
                {
                    warning = $"card_index {cardIndex.Value} out of range (0..{newChoice.CandidateCards.Count - 1}); left choice pending.";
                    claimed.Add(new { reward_index = idx, kind = entry.Kind, ok = false, warning });
                }
            }
            else
            {
                claimed.Add(new { reward_index = idx, kind = entry.Kind, ok = true, choice_opened = true, choice_id = newChoice.ChoiceId });
            }
        }

        var pendingAfter = await MainThreadDispatcher.RunAsync(() =>
            PlayerChoiceTracker.Instance.GetPendingForPeer(peerId).Select(StateObserver.SerializePendingChoice).ToList()
        ).ConfigureAwait(false);

        bool didSkipRemaining = false;
        if (skipRemaining && pendingAfter.Count == 0 && !setInfo.DisallowSkipping)
        {
            await Task.Delay(80).ConfigureAwait(false);
            didSkipRemaining = await MainThreadDispatcher.RunAsync(() =>
            {
                // Only send SkipRewardSet if this reward set is still open on the stack (avoid exception when claiming all auto-closed it).
                if (StateObserver.InspectRewardSet(peerId, setInfo.SetId) == null)
                    return false;
                mgr.SkipRewardSet(peerId, setInfo.SetId);
                return true;
            }).ConfigureAwait(false);
        }

        if (claimed.Count > 0 || didSkipRemaining)
        {
            string logText = pickedSummary != null
                ? $"一键领奖完成（选牌：{pickedSummary}）"
                : $"一键领奖完成（共 {claimed.Count} 项）";
            TeammateChatHub.Instance.AddSystemLog(logText);
        }

        (bool votedSingle, MegaCrit.Sts2.Core.Map.MapCoord? coord, bool votedNextAct) autoVote = (false, null, false);
        if (pendingAfter.Count == 0)
        {
            await Task.Delay(100).ConfigureAwait(false);
            autoVote = await MainThreadDispatcher.RunAsync(() =>
            {
                bool vs = mgr.TryAutoVoteSinglePath(peerId, "claim_rewards", out var c);
                bool vn = !vs && mgr.TryAutoVoteNextAct(peerId, "claim_rewards");
                return (vs, c, vn);
            }).ConfigureAwait(false);
        }

        return new
        {
            ok = warning == null,
            peer_id = peerId,
            kind = "claim_rewards",
            set_id = setInfo.SetId,
            claimed_count = claimed.Count,
            claimed,
            card_choice_answered = anyCardAnswered,
            card_picked = pickedSummary,
            skipped_remaining = didSkipRemaining,
            auto_voted_single_path = autoVote.votedSingle && autoVote.coord.HasValue
                ? new { col = autoVote.coord.Value.col, row = autoVote.coord.Value.row }
                : null,
            auto_voted_next_act = autoVote.votedNextAct ? (bool?)true : null,
            warning,
            pending_choices = pendingAfter,
            state_generation = mgr.StateGeneration
        };
    }

    private static async Task<object> ExecuteTurnBatchAsync(JsonElement args, string? sessionId)
    {
        if (!TryProp(args, "actions", out var actionsEl) || actionsEl.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("'actions' array is required.");

        var actionList = actionsEl.EnumerateArray().Select(a => a.Clone()).ToList();
        if (actionList.Count == 0)
            throw new ArgumentException("'actions' array cannot be empty.");
        if (actionList.Count > 25)
            throw new ArgumentException("'actions' array cannot exceed 25 steps per batch.");

        ulong? requestedPeer = GetULong(args, "peer_id");
        int stepDelayMs = Math.Clamp(GetInt(args, "step_delay_ms") ?? 450, 80, 1500);
        bool stopOnChoice = GetBool(args, "stop_on_choice") ?? true;
        bool stopOnError = GetBool(args, "stop_on_error") ?? true;
        int waitNextMs = Math.Clamp(GetInt(args, "wait_for_next_actionable_ms") ?? 0, 0, 180000);

        ulong peerId = await MainThreadDispatcher.RunAsync(() => VirtualTeammateManager.Instance.ResolveDefaultPeerId(requestedPeer)).ConfigureAwait(false);
        var results = new List<object>(actionList.Count);
        string? stoppedReason = null;
        int executedCount = 0;
        bool endedTurnInBatch = false;
        int? endTurnRound = null;
        bool lastStepMightTriggerChoice = false;
        long lastStepStartGen = VirtualTeammateManager.Instance.StateGeneration;

        for (int i = 0; i < actionList.Count; i++)
        {
            var step = actionList[i];
            string stepType = RequireString(step, "type");

            if (stepType == "chat")
            {
                string msg = RequireString(step, "message");
                string? tag = GetString(step, "tag");
                bool autoExpand = GetBool(step, "auto_expand") ?? false;
                var entry = TeammateChatHub.Instance.AddAssistantMessage(msg, null, tag, autoExpand);
                results.Add(new { index = i, type = stepType, ok = true, message_id = entry.Id });
                executedCount++;
                continue;
            }

            if (stepType == "react")
            {
                string reaction = RequireString(step, "reaction");
                float x = (float)(GetDouble(step, "x") ?? 0.5);
                float y = (float)(GetDouble(step, "y") ?? 0.5);
                var reactErr = await MainThreadDispatcher.RunAsync<string?>(() =>
                {
                    try
                    {
                        VirtualTeammateManager.Instance.SendReaction(peerId, reaction, x, y);
                        return null;
                    }
                    catch (Exception ex) { return ex.Message; }
                }).ConfigureAwait(false);

                results.Add(new { index = i, type = stepType, ok = reactErr == null, reaction, error = reactErr });
                if (reactErr == null) executedCount++;
                else if (stopOnError) { stoppedReason = $"error_at_step_{i}"; break; }
                continue;
            }

            uint? requestedTargetId = (stepType == "play_card" || stepType == "use_potion") ? GetUInt(step, "target_combat_id") : null;
            List<uint>? inlineChoiceCardIds = (stepType == "play_card" || stepType == "use_potion")
                ? GetUIntList(step, "choice_combat_card_ids")
                : null;

            // Gameplay actions: pre-check combat active, paused action / pending PlayerChoice, and target alive/present/hittable.
            var preCheck = await MainThreadDispatcher.RunAsync(() =>
            {
                bool inCombat = CombatManager.Instance?.IsInProgress == true;
                int pendingCount = PlayerChoiceTracker.Instance.GetPendingForPeer(peerId).Count;
                uint? pausedId = PlayerChoiceTracker.Instance.GetPausedActionId(peerId);
                bool targetDead = false;
                if (inCombat && requestedTargetId.HasValue)
                {
                    var rs = VirtualTeammateManager.GetCurrentRunState();
                    var cs = (rs?.CurrentRoom as CombatRoom)?.CombatState;
                    var target = cs?.Creatures.FirstOrDefault(c => c.CombatId == requestedTargetId.Value);
                    if (target == null || !target.IsAlive || !target.IsHittable || target.CurrentHp <= 0)
                        targetDead = true;
                }
                return (inCombat, pendingCount, pausedId, targetDead);
            }).ConfigureAwait(false);

            // If previous action just paused for a choice whose choice_id is about to register, give it a short tick.
            if (preCheck.inCombat && preCheck.pendingCount == 0 && preCheck.pausedId.HasValue && stopOnChoice)
            {
                await Task.Delay(250).ConfigureAwait(false);
                preCheck = await MainThreadDispatcher.RunAsync(() =>
                {
                    bool inCombat = CombatManager.Instance?.IsInProgress == true;
                    int pendingCount = PlayerChoiceTracker.Instance.GetPendingForPeer(peerId).Count;
                    uint? pausedId = PlayerChoiceTracker.Instance.GetPausedActionId(peerId);
                    return (inCombat, pendingCount, pausedId, preCheck.targetDead);
                }).ConfigureAwait(false);
            }

            if (!preCheck.inCombat)
            {
                stoppedReason = "combat_ended";
                break;
            }
            if (stopOnChoice && preCheck.pendingCount > 0)
            {
                stoppedReason = "pending_choice";
                break;
            }
            if (preCheck.targetDead)
            {
                stoppedReason = "target_dead";
                break;
            }

            HashSet<uint>? beforeChoiceIds = null;
            if (inlineChoiceCardIds != null && inlineChoiceCardIds.Count > 0)
            {
                beforeChoiceIds = await MainThreadDispatcher.RunAsync(() =>
                    new HashSet<uint>(PlayerChoiceTracker.Instance.GetPendingForPeer(peerId).Select(p => p.ChoiceId))
                ).ConfigureAwait(false);
            }

            lastStepStartGen = VirtualTeammateManager.Instance.StateGeneration;

            var stepOutcome = await MainThreadDispatcher.RunAsync(() =>
            {
                var mgr = VirtualTeammateManager.Instance;
                try
                {
                    switch (stepType)
                    {
                        case "play_card":
                        {
                            uint? combatCardId = GetUInt(step, "combat_card_id");
                            int? handIndex = GetInt(step, "hand_index");
                            uint? targetCombatId = GetUInt(step, "target_combat_id");
                            if (!combatCardId.HasValue && !handIndex.HasValue)
                                throw new ArgumentException("play_card requires combat_card_id or hand_index.");
                            mgr.PlayCard(peerId, combatCardId, handIndex, targetCombatId);
                            TeammateChatHub.Instance.AddSystemLog($"出牌：{(combatCardId.HasValue ? $"card#{combatCardId}" : $"手牌[{handIndex}]")}{(targetCombatId.HasValue ? $" → 目标#{targetCombatId}" : "")}");
                            return (true, (string?)null, (object)new { index = i, type = stepType, ok = true, combat_card_id = combatCardId, hand_index = handIndex, target_combat_id = targetCombatId });
                        }
                        case "use_potion":
                        case "discard_potion":
                        {
                            uint slotIndex = GetUInt(step, "slot_index") ?? throw new ArgumentException($"{stepType} requires slot_index.");
                            bool discard = stepType == "discard_potion";
                            uint? targetCombatId = GetUInt(step, "target_combat_id");
                            ulong? targetPlayerId = GetULong(step, "target_player_id");
                            mgr.UseOrDiscardPotion(peerId, slotIndex, discard, targetCombatId, targetPlayerId);
                            TeammateChatHub.Instance.AddSystemLog(discard ? $"丢弃了 {slotIndex + 1} 号药水。" : $"使用了 {slotIndex + 1} 号药水。");
                            return (true, (string?)null, (object)new { index = i, type = stepType, ok = true, slot_index = slotIndex, discard });
                        }
                        case "end_turn":
                        {
                            bool undo = GetBool(step, "undo") ?? false;
                            if (!undo)
                            {
                                var rs = VirtualTeammateManager.GetCurrentRunState();
                                endTurnRound = (rs?.CurrentRoom as CombatRoom)?.CombatState?.RoundNumber;
                                endedTurnInBatch = true;
                            }
                            mgr.EndTurn(peerId, undo);
                            TeammateChatHub.Instance.AddSystemLog(undo ? "取消了结束回合。" : "已结束本回合。");
                            return (true, (string?)null, (object)new { index = i, type = stepType, ok = true, undo });
                        }
                        default:
                            throw new ArgumentException($"Unsupported batch action type '{stepType}'.");
                    }
                }
                catch (Exception ex)
                {
                    return (false, (string?)ex.Message, (object)new { index = i, type = stepType, ok = false, error = ex.Message });
                }
            }).ConfigureAwait(false);

            if (!stepOutcome.Item1)
            {
                results.Add(stepOutcome.Item3);
                if (stopOnError)
                {
                    stoppedReason = $"error_at_step_{i}";
                    break;
                }
                continue;
            }

            executedCount++;

            // Optimization 3: Inline pre-specified combat card choice handling with strict candidate validation.
            if (inlineChoiceCardIds != null && inlineChoiceCardIds.Count > 0 && beforeChoiceIds != null)
            {
                lastStepMightTriggerChoice = false;
                var newChoice = await WaitForNewPendingChoiceAsync(
                    peerId,
                    beforeChoiceIds,
                    lastStepStartGen,
                    maxWaitMs: 1500,
                    stopIfCombatEnded: true,
                    stopIfNotPausedAfterMs: true,
                    notPausedThresholdMs: 650).ConfigureAwait(false);

                if (newChoice == null)
                {
                    bool stillInCombat = await MainThreadDispatcher.RunAsync(() => CombatManager.Instance?.IsInProgress == true).ConfigureAwait(false);
                    results.Add(new
                    {
                        index = i,
                        type = stepType,
                        ok = true,
                        auto_choice = stillInCombat ? "no_choice_triggered" : "combat_ended"
                    });
                    if (!stillInCombat)
                    {
                        stoppedReason = "combat_ended";
                        break;
                    }
                }
                else
                {
                    var validation = await MainThreadDispatcher.RunAsync(() =>
                    {
                        if (newChoice.SuggestedType != PlayerChoiceType.CombatCard)
                            return (false, $"Choice #{newChoice.ChoiceId} expects {newChoice.SuggestedType}, not CombatCard.");
                        if (inlineChoiceCardIds.Count < newChoice.MinSelect || inlineChoiceCardIds.Count > newChoice.MaxSelect)
                            return (false, $"Choice #{newChoice.ChoiceId} expects {newChoice.MinSelect}..{newChoice.MaxSelect} cards, got {inlineChoiceCardIds.Count}.");

                        var validIds = new HashSet<uint>(
                            newChoice.CandidateCards.Where(c => c.CombatCardId.HasValue).Select(c => c.CombatCardId!.Value));
                        var distinctReq = new HashSet<uint>();
                        foreach (uint cid in inlineChoiceCardIds)
                        {
                            if (!validIds.Contains(cid))
                                return (false, $"Pre-selected combat_card_id {cid} is not in candidates of choice #{newChoice.ChoiceId} ({newChoice.Source}).");
                            if (!distinctReq.Add(cid))
                                return (false, $"Duplicate combat_card_id {cid} in choice_combat_card_ids.");
                        }

                        VirtualTeammateManager.Instance.AnswerPlayerChoice(
                            peerId,
                            newChoice.ChoiceId,
                            "combat_cards",
                            inlineChoiceCardIds,
                            null,
                            null,
                            null,
                            newChoice.ActionId);
                        TeammateChatHub.Instance.AddSystemLog($"自动选牌：{string.Join(",", inlineChoiceCardIds.Select(id => $"card#{id}"))}");
                        return (true, (string?)null);
                    }).ConfigureAwait(false);

                    if (!validation.Item1)
                    {
                        results.Add(new
                        {
                            index = i,
                            type = stepType,
                            ok = true,
                            auto_choice = "mismatch_paused",
                            auto_choice_error = validation.Item2,
                            choice_id = newChoice.ChoiceId
                        });
                        stoppedReason = "pending_choice_mismatch";
                        break;
                    }

                    // Wait briefly for the paused PlayCardAction to resume and finish before next step.
                    var resumeDeadline = DateTimeOffset.UtcNow.AddMilliseconds(550);
                    while (DateTimeOffset.UtcNow < resumeDeadline)
                    {
                        await Task.Delay(60).ConfigureAwait(false);
                        bool resumed = await MainThreadDispatcher.RunAsync(() =>
                            PlayerChoiceTracker.Instance.GetChoice(peerId, newChoice.ChoiceId) == null
                            && PlayerChoiceTracker.Instance.GetPausedActionId(peerId) == null
                        ).ConfigureAwait(false);
                        if (resumed)
                            break;
                    }
                    await Task.Delay(100).ConfigureAwait(false);

                    results.Add(new
                    {
                        index = i,
                        type = stepType,
                        ok = true,
                        auto_choice = "answered",
                        choice_id = newChoice.ChoiceId,
                        chosen_combat_card_ids = inlineChoiceCardIds
                    });
                }

                if (i < actionList.Count - 1)
                    await Task.Delay(Math.Min(stepDelayMs, 250)).ConfigureAwait(false);
                continue;
            }

            results.Add(stepOutcome.Item3);
            lastStepMightTriggerChoice = (stepType == "play_card" || stepType == "use_potion");

            if (i < actionList.Count - 1)
                await Task.Delay(stepDelayMs).ConfigureAwait(false);
        }

        // Optimization 2: Dynamic event-driven settle when batch ends on play_card/use_potion without end_turn,
        // so 300-700ms async PlayerChoice popups (Armaments / Headbutt / Discovery) are captured in this very response!
        if (stoppedReason == null && !endedTurnInBatch && lastStepMightTriggerChoice)
        {
            var mgr = VirtualTeammateManager.Instance;
            var settleStart = DateTimeOffset.UtcNow;
            long cursorGen = lastStepStartGen;

            while (true)
            {
                var snap = await MainThreadDispatcher.RunAsync(() =>
                {
                    bool inCombat = CombatManager.Instance?.IsInProgress == true;
                    int pendingCount = PlayerChoiceTracker.Instance.GetPendingForPeer(peerId).Count;
                    uint? pausedId = PlayerChoiceTracker.Instance.GetPausedActionId(peerId);
                    return (inCombat, pendingCount, pausedId);
                }).ConfigureAwait(false);

                if (snap.pendingCount > 0)
                {
                    stoppedReason = "pending_choice";
                    break;
                }
                if (!snap.inCombat)
                {
                    stoppedReason = "combat_ended";
                    break;
                }

                double elapsedMs = (DateTimeOffset.UtcNow - settleStart).TotalMilliseconds;
                int hardCapMs = snap.pausedId.HasValue ? 1200 : 650;
                if (elapsedMs >= hardCapMs)
                    break;

                int waitSlice = Math.Min((int)(hardCapMs - elapsedMs), 110);
                if (waitSlice <= 0) break;
                long nextGen = await mgr.WaitForStateChangeAsync(cursorGen, waitSlice).ConfigureAwait(false);
                if (nextGen > cursorGen)
                    cursorGen = nextGen;
            }
        }
        else
        {
            // Fast settle tick for end_turn or already-stopped batches.
            await Task.Delay(Math.Min(stepDelayMs, 200)).ConfigureAwait(false);
        }

        if (waitNextMs > 0 && endedTurnInBatch && stoppedReason == null)
        {
            long afterGen = VirtualTeammateManager.Instance.StateGeneration;
            var waitResult = await WaitForChangeCoreAsync(
                sinceGeneration: afterGen,
                timeoutMs: waitNextMs,
                peerId: peerId,
                verbose: false,
                waitUntilActionable: true,
                minNextCombatRound: endTurnRound ?? 0,
                sessionId: sessionId).ConfigureAwait(false);

            return new
            {
                ok = true,
                peer_id = peerId,
                executed_count = executedCount,
                total_count = actionList.Count,
                stopped_reason = stoppedReason,
                waited_for_next_actionable = true,
                results,
                next_state = waitResult
            };
        }

        var finalObs = await SafeBuildObservationAsync(peerId, includeDeck: false, verbose: false).ConfigureAwait(false);

        return new
        {
            ok = stoppedReason == null
                || stoppedReason == "combat_ended"
                || stoppedReason == "pending_choice"
                || stoppedReason == "pending_choice_mismatch"
                || stoppedReason == "target_dead",
            peer_id = peerId,
            executed_count = executedCount,
            total_count = actionList.Count,
            stopped_reason = stoppedReason,
            results,
            observation = finalObs
        };
    }

    // ---- JSON helpers ----

    private static bool TryProp(JsonElement obj, string name, out JsonElement val)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out val) && val.ValueKind != JsonValueKind.Null)
            return true;
        val = default;
        return false;
    }

    private static string? GetString(JsonElement obj, string name) =>
        TryProp(obj, name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string RequireString(JsonElement obj, string name) =>
        GetString(obj, name) ?? throw new ArgumentException($"'{name}' is required.");

    private static bool? GetBool(JsonElement obj, string name) =>
        TryProp(obj, name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : null;

    private static int? GetInt(JsonElement obj, string name) =>
        TryProp(obj, name, out var v) && v.TryGetInt32(out int n) ? n : null;

    private static uint? GetUInt(JsonElement obj, string name) =>
        TryProp(obj, name, out var v) && v.TryGetUInt32(out uint n) ? n : null;

    private static long? GetLong(JsonElement obj, string name) =>
        TryProp(obj, name, out var v) && v.TryGetInt64(out long n) ? n : null;

    private static ulong? GetULong(JsonElement obj, string name) =>
        TryProp(obj, name, out var v) && v.TryGetUInt64(out ulong n) ? n : null;

    private static double? GetDouble(JsonElement obj, string name) =>
        TryProp(obj, name, out var v) && v.TryGetDouble(out double d) ? d : null;

    private static List<uint>? GetUIntList(JsonElement obj, string name)
    {
        if (!TryProp(obj, name, out var v) || v.ValueKind != JsonValueKind.Array) return null;
        var list = new List<uint>();
        foreach (var el in v.EnumerateArray())
            if (el.TryGetUInt32(out uint n)) list.Add(n);
        return list;
    }

    private static List<int>? GetIntList(JsonElement obj, string name)
    {
        if (!TryProp(obj, name, out var v) || v.ValueKind != JsonValueKind.Array) return null;
        var list = new List<int>();
        foreach (var el in v.EnumerateArray())
            if (el.TryGetInt32(out int n)) list.Add(n);
        return list;
    }

    private static List<string>? GetStringList(JsonElement obj, string name)
    {
        if (!TryProp(obj, name, out var v) || v.ValueKind != JsonValueKind.Array) return null;
        var list = new List<string>();
        foreach (var el in v.EnumerateArray())
            if (el.ValueKind == JsonValueKind.String && el.GetString() is string s) list.Add(s);
        return list;
    }
}
