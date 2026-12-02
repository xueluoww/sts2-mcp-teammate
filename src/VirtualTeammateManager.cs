using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Models;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Connection;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Flavor;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Unlocks;

namespace Sts2McpTeammate;

public sealed class VirtualBotInfo
{
    public ulong PeerId { get; init; }
    public string Name { get; set; } = "Antigravity";
    public string? DesiredCharacterId { get; set; }
    public bool DesiredReady { get; set; }
    public bool LobbyJoinSent { get; set; }
}

/// <summary>
/// Central coordinator for virtual local teammates running inside NetHostGameService.
/// </summary>
public sealed class VirtualTeammateManager
{
    public static VirtualTeammateManager Instance { get; } = new();

    private const ulong BotPeerIdBase = 900001UL;

    private static readonly FieldInfo? HostServiceNetHostField =
        typeof(NetHostGameService).GetField("_netHost", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? HostServiceHandshakeField =
        typeof(NetHostGameService).GetField("_handshakeManager", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? EventSyncPageIndexField =
        typeof(EventSynchronizer).GetField("_pageIndex", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? TreasureCurrentRoundField =
        typeof(TreasureRoomRelicSynchronizer).GetField("_currentRound", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? ActChangeReadyPlayersField =
        typeof(ActChangeSynchronizer).GetField("_readyPlayers", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo? RunManagerStateProp =
        typeof(RunManager).GetProperty("State", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    public static RunState? GetCurrentRunState()
    {
        var rm = RunManager.Instance;
        return rm == null ? null : RunManagerStateProp?.GetValue(rm) as RunState;
    }

    private readonly ConcurrentDictionary<ulong, VirtualBotInfo> _bots = new();
    private readonly ConcurrentDictionary<ulong, string> _readyEnemyTurnSentKey = new();
    private readonly ConcurrentDictionary<ulong, int> _autoNextActVotedActByPeer = new();
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _lastCombatSyncUtc = new();
    private readonly object _waitLock = new();
    private TaskCompletionSource<long> _stateChangeSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _stateGeneration;
    private string _lastChangeReason = "init";
    private bool _gameplayEventsHooked;

    private static readonly HashSet<string> IgnoredNoisyMessageTypes = new(StringComparer.Ordinal)
    {
        "PeerInputMessage",
        "HeartbeatRequestMessage",
        "HeartbeatResponseMessage",
        "ChecksumDataMessage",
        "RestSiteOptionHoveredMessage",
        "MapDrawingsMessage",
        "MapDrawingModeChangedMessage",
        "MapPingMessage",
        "EndTurnPingMessage"
    };

    public VirtualPeerNetHost? ActiveVirtualHost { get; private set; }
    public NetHostGameService? ActiveHostService { get; private set; }
    public StartRunLobby? ActiveStartLobby { get; private set; }
    public LoadRunLobby? ActiveLoadLobby { get; private set; }

    public long StateGeneration => Interlocked.Read(ref _stateGeneration);
    public string LastChangeReason => _lastChangeReason;

    public bool IsVirtualPeer(ulong peerId) => _bots.ContainsKey(peerId);

    public bool TryGetBotName(ulong peerId, out string name)
    {
        if (_bots.TryGetValue(peerId, out var info))
        {
            name = info.Name;
            return true;
        }
        name = "";
        return false;
    }

    public IReadOnlyList<VirtualBotInfo> GetBots() =>
        _bots.Values.OrderBy(b => b.PeerId).ToList();

    public void NotifyStateChanged(string reason)
    {
        long gen = Interlocked.Increment(ref _stateGeneration);
        _lastChangeReason = reason;
        lock (_waitLock)
        {
            var prev = _stateChangeSignal;
            _stateChangeSignal = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            prev.TrySetResult(gen);
        }
    }

    public async Task<long> WaitForStateChangeAsync(long sinceGeneration, int timeoutMs)
    {
        if (StateGeneration > sinceGeneration)
            return StateGeneration;

        Task<long> waitTask;
        lock (_waitLock)
        {
            if (StateGeneration > sinceGeneration)
                return StateGeneration;
            waitTask = _stateChangeSignal.Task;
        }

        using var cts = new CancellationTokenSource(Math.Clamp(timeoutMs, 100, 300000));
        var delayTask = Task.Delay(Timeout.Infinite, cts.Token);
        var completed = await Task.WhenAny(waitTask, delayTask).ConfigureAwait(false);
        if (completed == waitTask)
            return await waitTask.ConfigureAwait(false);
        return StateGeneration;
    }

    /// <summary>
    /// Wraps NetHostGameService._netHost with VirtualPeerNetHost immediately after StartSteamHost or StartENetHost.
    /// </summary>
    public void AttachToHostService(NetHostGameService hostService)
    {
        if (hostService == null || HostServiceNetHostField == null)
            return;

        var current = HostServiceNetHostField.GetValue(hostService) as NetHost;
        if (current == null)
            return;

        if (current is VirtualPeerNetHost existing)
        {
            ActiveHostService = hostService;
            ActiveVirtualHost = existing;
            return;
        }

        var wrapped = new VirtualPeerNetHost(current, hostService, hostService);
        HostServiceNetHostField.SetValue(hostService, wrapped);

        ActiveHostService = hostService;
        ActiveVirtualHost = wrapped;

        hostService.ClientConnected += OnHostClientConnected;
        Log.Info($"[{ModEntry.ModId}] Attached VirtualPeerNetHost decorator around {current.GetType().Name} (Host NetId={current.NetId})", 0);
        NotifyStateChanged("host_attached");
    }

    public void RegisterStartLobby(StartRunLobby lobby)
    {
        ActiveStartLobby = lobby;
        ActiveLoadLobby = null;
        if (lobby.NetService is NetHostGameService hostSvc)
            AttachToHostService(hostSvc);
        NotifyStateChanged("start_lobby_created");
    }

    public void RegisterLoadLobby(LoadRunLobby lobby)
    {
        ActiveLoadLobby = lobby;
        ActiveStartLobby = null;
        if (lobby.NetService is NetHostGameService hostSvc)
            AttachToHostService(hostSvc);
        NotifyStateChanged("load_lobby_created");
    }

    public bool IsPeerHandshaking(NetHostGameService hostService, ulong peerId)
    {
        if (HostServiceHandshakeField?.GetValue(hostService) is HandshakeManager hm)
            return hm.IsHandshaking(peerId);
        return false;
    }

    public void OnHostStopped(VirtualPeerNetHost host, IReadOnlyList<ulong> disconnectedBots)
    {
        foreach (ulong id in disconnectedBots)
        {
            _bots.TryRemove(id, out _);
            _readyEnemyTurnSentKey.TryRemove(id, out _);
            _autoNextActVotedActByPeer.TryRemove(id, out _);
        }

        if (ActiveVirtualHost == host)
        {
            ActiveVirtualHost = null;
            ActiveHostService = null;
            ActiveStartLobby = null;
            ActiveLoadLobby = null;
        }

        PlayerChoiceTracker.Instance.Clear();
        NotifyStateChanged("host_stopped");
    }

    public void OnVirtualPeerDisconnected(ulong peerId)
    {
        _bots.TryRemove(peerId, out _);
        _readyEnemyTurnSentKey.TryRemove(peerId, out _);
        NotifyStateChanged($"bot_disconnected:{peerId}");
    }

    public void OnMessageDeliveredToVirtualPeer(ulong botPeerId, INetMessage msg, ulong senderId)
    {
        if (msg == null) return;
        string typeName = msg.GetType().Name;
        if (IgnoredNoisyMessageTypes.Contains(typeName) ||
            typeName.Contains("Input", StringComparison.OrdinalIgnoreCase) ||
            typeName.Contains("Hover", StringComparison.OrdinalIgnoreCase) ||
            typeName.Contains("Cursor", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Only meaningful gameplay/sync messages wake sts2_wait_for_change.
        NotifyStateChanged($"msg:{typeName}");
    }

    public void EnsureGameplayEventHooks()
    {
        if (_gameplayEventsHooked) return;
        try
        {
            var rm = RunManager.Instance;
            var cm = CombatManager.Instance;
            if (rm == null && cm == null) return;

            _gameplayEventsHooked = true;
            if (rm != null)
            {
                rm.RunStarted += _ => NotifyStateChanged("run_started");
                rm.RoomEntered += () => NotifyStateChanged("room_entered");
                rm.ActEntered += () => NotifyStateChanged("act_entered");
            }
            if (cm != null)
            {
                cm.CombatBegan += _ =>
                {
                    _readyEnemyTurnSentKey.Clear();
                    NotifyStateChanged("combat_began");
                };
                cm.CombatEnded += _ =>
                {
                    _readyEnemyTurnSentKey.Clear();
                    NotifyStateChanged("combat_ended");
                };
                cm.TurnStarted += _ => NotifyStateChanged("turn_started");
                cm.TurnEnded += _ => NotifyStateChanged("turn_ended");
                cm.PlayerEndedTurn += (_, _) => NotifyStateChanged("player_ended_turn");
                cm.PlayerUnendedTurn += _ => NotifyStateChanged("player_unended_turn");
            }
            Log.Info($"[{ModEntry.ModId}] Subscribed to RunManager & CombatManager instant wakeup events.", 0);
        }
        catch (Exception ex)
        {
            _gameplayEventsHooked = false;
            Log.Warn($"[{ModEntry.ModId}] Could not subscribe gameplay events yet: {ex.Message}", 0);
        }
    }

    public bool TryUnwrapHostForInvite(NetHostGameService hostService, out VirtualPeerNetHost? previous)
    {
        previous = null;
        if (hostService == null || HostServiceNetHostField == null)
            return false;
        if (HostServiceNetHostField.GetValue(hostService) is VirtualPeerNetHost vhost)
        {
            previous = vhost;
            HostServiceNetHostField.SetValue(hostService, vhost.InnerHost);
            return true;
        }
        return false;
    }

    public void RestoreWrappedHostAfterInvite(NetHostGameService hostService, VirtualPeerNetHost? previous)
    {
        if (hostService == null || previous == null || HostServiceNetHostField == null)
            return;
        HostServiceNetHostField.SetValue(hostService, previous);
    }

    /// <summary>
    /// Triggered after HandshakeManager succeeds for a newly connected peer.
    /// Automatically sends ClientLobbyJoinRequestMessage / ClientLoadJoinRequestMessage for virtual peers!
    /// </summary>
    private void OnHostClientConnected(ulong peerId)
    {
        if (!_bots.TryGetValue(peerId, out var bot) || ActiveVirtualHost == null)
            return;

        MainThreadDispatcher.Post(() =>
        {
            if (ActiveVirtualHost == null || !ActiveVirtualHost.HasVirtualPeer(peerId) || bot.LobbyJoinSent)
                return;

            bot.LobbyJoinSent = true;

            if (ActiveLoadLobby != null)
            {
                ActiveVirtualHost.InjectMessageFromVirtualPeer(peerId, new ClientLoadJoinRequestMessage());
                if (bot.DesiredReady)
                {
                    MainThreadDispatcher.Post(() =>
                    {
                        if (ActiveVirtualHost != null && ActiveVirtualHost.HasVirtualPeer(peerId))
                            ActiveVirtualHost.InjectMessageFromVirtualPeer(peerId, new LobbyPlayerSetReadyMessage { ready = true });
                    });
                }
            }
            else if (ActiveStartLobby != null)
            {
                var progress = SaveManager.Instance?.Progress;
                var unlockState = progress != null
                    ? new UnlockState(progress).ToSerializable()
                    : UnlockState.all.ToSerializable();

                var joinReq = new ClientLobbyJoinRequestMessage
                {
                    unlockState = unlockState,
                    maxStandardAscension = progress?.MaxMultiplayerAscension ?? 0,
                    maxBlitzAscension = 0
                };
                ActiveVirtualHost.InjectMessageFromVirtualPeer(peerId, joinReq);

                MainThreadDispatcher.Post(() =>
                {
                    if (ActiveVirtualHost == null || !ActiveVirtualHost.HasVirtualPeer(peerId))
                        return;

                    if (!string.IsNullOrWhiteSpace(bot.DesiredCharacterId))
                    {
                        var charModel = ResolveCharacter(bot.DesiredCharacterId);
                        if (charModel != null)
                        {
                            ActiveVirtualHost.InjectMessageFromVirtualPeer(peerId, new LobbyPlayerChangedCharacterMessage
                            {
                                character = charModel,
                                isRotatingDread = false
                            });
                        }
                    }

                    if (bot.DesiredReady)
                    {
                        ActiveVirtualHost.InjectMessageFromVirtualPeer(peerId, new LobbyPlayerSetReadyMessage
                        {
                            ready = true
                        });
                    }

                    NotifyStateChanged($"bot_joined_lobby:{peerId}");
                });
            }
        });
    }

    public void TryReplyCombatSyncForPeer(ulong botPeerId)
    {
        if (ActiveVirtualHost == null || !ActiveVirtualHost.HasVirtualPeer(botPeerId))
            return;

        var now = DateTimeOffset.UtcNow;
        if (_lastCombatSyncUtc.TryGetValue(botPeerId, out var prevSync) && (now - prevSync).TotalMilliseconds < 1000)
            return;

        var runState = GetCurrentRunState();
        var player = runState?.GetPlayer(botPeerId);
        if (player == null)
            return;

        _lastCombatSyncUtc[botPeerId] = now;
        var msg = new SyncPlayerDataMessage
        {
            player = player.ToSerializable()
        };
        ActiveVirtualHost.InjectMessageFromVirtualPeer(botPeerId, msg);
    }

    public void TryReplyCombatSyncForAllBots()
    {
        foreach (ulong botId in _bots.Keys.ToList())
            TryReplyCombatSyncForPeer(botId);
    }

    public void TrySendReadyToBeginEnemyTurn(ulong botPeerId)
    {
        if (ActiveVirtualHost == null || !ActiveVirtualHost.HasVirtualPeer(botPeerId))
            return;

        var cm = CombatManager.Instance;
        if (cm == null || !cm.IsInProgress)
            return;

        // ReadyToBeginEnemyTurnAction is enqueued right after EndTurnPhaseOne finishes,
        // when AllPlayersReadyToEndTurn() is true and enemy turn has not started yet.
        if (!cm.AllPlayersReadyToEndTurn() || cm.IsEnemyTurnStarted)
            return;

        // Do not prematurely confirm if this virtual teammate still has an unresolved end-of-turn choice (e.g. Retain).
        if (PlayerChoiceTracker.Instance.GetPendingForPeer(botPeerId).Count > 0)
            return;

        var runState = GetCurrentRunState();
        if (runState == null)
            return;

        var player = runState.GetPlayer(botPeerId);
        if (player == null)
            return;

        int round = (runState.CurrentRoom as MegaCrit.Sts2.Core.Rooms.CombatRoom)?.CombatState?.RoundNumber
            ?? player.PlayerCombatState?.TurnNumber
            ?? 0;
        string key = $"{cm.CurrentCombatId}:{round}";
        if (_readyEnemyTurnSentKey.TryGetValue(botPeerId, out var prev) && prev == key)
            return;

        _readyEnemyTurnSentKey[botPeerId] = key;
        Log.Info($"[{ModEntry.ModId}] Auto-sending NetReadyToBeginEnemyTurnAction for virtual peer {botPeerId} (combat={cm.CurrentCombatId}, round={round}).", 0);
        SendEnqueueAction(ActiveVirtualHost, botPeerId, runState, new NetReadyToBeginEnemyTurnAction());
    }

    public void TrySendReadyToBeginEnemyTurnForAllBots()
    {
        foreach (ulong botId in _bots.Keys.ToList())
            TrySendReadyToBeginEnemyTurn(botId);
    }

    // ==================== MCP Action Commands (Main Thread) ====================

    public VirtualBotInfo SpawnTeammate(string? name, string? characterId, bool ready, ulong? forcedPeerId = null)
    {
        EnsureActiveHost();

        if (ActiveStartLobby == null && ActiveLoadLobby == null)
            throw new InvalidOperationException("No active multiplayer host lobby found. Open Multiplayer -> Host (Standard/Custom/Load) in the game first.");

        ulong botId = forcedPeerId ?? AllocateNextBotPeerId();
        if (ActiveVirtualHost!.HasVirtualPeer(botId))
            throw new InvalidOperationException($"Virtual peer {botId} is already connected.");

        // For LoadRunLobby, auto-pick an unconnected player ID from the save file if forcedPeerId was not specified!
        if (forcedPeerId == null && ActiveLoadLobby != null)
        {
            var hostNetId = ActiveHostService!.NetId;
            var connectedIds = new HashSet<ulong>(ActiveLoadLobby.Players.Select(p => p.id));
            var missingFromSave = ActiveLoadLobby.Run.Players
                .Select(p => p.NetId)
                .FirstOrDefault(id => id != hostNetId && !connectedIds.Contains(id));
            if (missingFromSave != 0)
                botId = missingFromSave;
        }

        var info = new VirtualBotInfo
        {
            PeerId = botId,
            Name = string.IsNullOrWhiteSpace(name) ? ModEntry.Config.DefaultTeammateName : name.Trim(),
            DesiredCharacterId = characterId,
            DesiredReady = ready,
            LobbyJoinSent = false
        };

        _bots[botId] = info;
        ActiveVirtualHost.ConnectVirtualPeer(botId);
        NotifyStateChanged($"bot_spawned:{botId}");
        return info;
    }

    public void LobbyChangeCharacter(ulong peerId, string characterId)
    {
        var host = RequireConnectedBot(peerId);
        var character = ResolveCharacter(characterId)
            ?? throw new ArgumentException($"Unknown character '{characterId}'. Available: {string.Join(", ", GetAvailableCharacterIds())}");

        _bots[peerId].DesiredCharacterId = character.Id.Entry;
        host.InjectMessageFromVirtualPeer(peerId, new LobbyPlayerChangedCharacterMessage
        {
            character = character,
            isRotatingDread = false
        });
        NotifyStateChanged($"bot_character:{peerId}:{character.Id.Entry}");
    }

    public void LobbySetReady(ulong peerId, bool ready)
    {
        var host = RequireConnectedBot(peerId);
        _bots[peerId].DesiredReady = ready;
        host.InjectMessageFromVirtualPeer(peerId, new LobbyPlayerSetReadyMessage { ready = ready });
        NotifyStateChanged($"bot_ready:{peerId}:{ready}");
    }

    public void RemoveTeammate(ulong peerId)
    {
        var host = RequireConnectedBot(peerId);
        host.DisconnectClient(peerId, NetError.Quit, now: true, debugReason: "Removed via MCP");
    }

    public void PlayCard(ulong peerId, uint? combatCardId, int? handIndex, uint? targetCombatId)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        var player = RequireBotPlayer(runState, peerId);
        var combatState = player.PlayerCombatState
            ?? throw new InvalidOperationException("Teammate is not currently in combat.");

        CardModel? card = null;
        if (combatCardId.HasValue)
        {
            NetCombatCardDb.Instance.TryGetCard(combatCardId.Value, out card);
        }
        else if (handIndex.HasValue)
        {
            var hand = combatState.Hand.Cards;
            if (handIndex.Value < 0 || handIndex.Value >= hand.Count)
                throw new ArgumentOutOfRangeException(nameof(handIndex), $"hand_index {handIndex.Value} out of range (0..{hand.Count - 1})");
            card = hand[handIndex.Value];
        }

        if (card == null)
            throw new InvalidOperationException("Card not found in hand / NetCombatCardDb.");
        if (card.Owner != player)
            throw new InvalidOperationException("Specified card does not belong to this virtual teammate.");
        if (card.Pile?.Type != PileType.Hand)
            throw new InvalidOperationException($"Card '{card.Title}' is no longer in hand (current pile: {card.Pile?.Type}).");

        var fullCombatState = (runState.CurrentRoom as CombatRoom)?.CombatState;
        if (targetCombatId.HasValue)
        {
            var target = fullCombatState?.Creatures.FirstOrDefault(c => c.CombatId == targetCombatId.Value);
            if (target == null || !target.IsAlive || !target.IsHittable || target.CurrentHp <= 0)
            {
                string aliveList = fullCombatState == null
                    ? "none"
                    : string.Join(", ", fullCombatState.Enemies.Where(e => e.IsAlive && e.IsHittable).Select(e => $"{e.CombatId}:{e.Name}({e.CurrentHp}HP)"));
                throw new InvalidOperationException($"Target creature #{targetCombatId.Value} is already dead or unavailable. Alive enemies: [{aliveList}].");
            }
        }
        else if (card.TargetType == TargetType.AnyEnemy)
        {
            throw new ArgumentException($"Card '{card.Title}' requires target_combat_id (TargetType=AnyEnemy).");
        }

        var action = new NetPlayCardAction
        {
            card = NetCombatCard.FromModel(card),
            modelId = card.Id,
            targetId = targetCombatId
        };

        SendEnqueueAction(host, peerId, runState, action);
    }

    public void EndTurn(ulong peerId, bool undo)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        var player = RequireBotPlayer(runState, peerId);
        var combatState = player.PlayerCombatState
            ?? throw new InvalidOperationException("Teammate is not currently in combat.");

        int turnNum = combatState.TurnNumber;
        if (undo)
            SendEnqueueAction(host, peerId, runState, new NetUndoEndPlayerTurnAction { turnNumber = turnNum });
        else
            SendEnqueueAction(host, peerId, runState, new NetEndPlayerTurnAction { turnNumber = turnNum });
    }

    public void UseOrDiscardPotion(ulong peerId, uint slotIndex, bool discard, uint? targetCombatId, ulong? targetPlayerId)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        var player = RequireBotPlayer(runState, peerId);
        bool inCombat = CombatManager.Instance?.IsInProgress == true;

        var potion = player.GetPotionAtSlotIndex((int)slotIndex)
            ?? throw new InvalidOperationException($"No potion at slot index {slotIndex}.");

        if (discard)
        {
            SendEnqueueAction(host, peerId, runState, new NetDiscardPotionGameAction
            {
                potionSlotIndex = slotIndex,
                wasEnqueuedInCombat = inCombat
            });
        }
        else
        {
            if (inCombat && targetCombatId.HasValue)
            {
                var fullCombatState = (runState.CurrentRoom as CombatRoom)?.CombatState;
                var target = fullCombatState?.Creatures.FirstOrDefault(c => c.CombatId == targetCombatId.Value);
                if (target == null || !target.IsAlive || !target.IsHittable || target.CurrentHp <= 0)
                    throw new InvalidOperationException($"Potion target creature #{targetCombatId.Value} is already dead or unavailable.");
            }

            SendEnqueueAction(host, peerId, runState, new NetUsePotionAction
            {
                potionIndex = slotIndex,
                targetId = targetCombatId,
                targetPlayerId = targetPlayerId,
                enqueuedInCombat = inCombat
            });
        }
    }

    public void VoteMapCoord(ulong peerId, int col, int row)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        var mapSync = RunManager.Instance?.MapSelectionSynchronizer
            ?? throw new InvalidOperationException("MapSelectionSynchronizer is not available.");

        var source = new MapLocation(runState.CurrentMapCoord, runState.CurrentActIndex);
        var vote = new MapVote
        {
            coord = new MapCoord(col, row),
            mapGenerationCount = mapSync.MapGenerationCount
        };

        SendEnqueueAction(host, peerId, runState, new NetVoteForMapCoordAction
        {
            source = source,
            destination = vote
        });
    }

    public void VoteNextAct(ulong peerId)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        _autoNextActVotedActByPeer[peerId] = runState.CurrentActIndex;
        SendEnqueueAction(host, peerId, runState, new NetVoteToMoveToNextActAction
        {
            currentActIndex = runState.CurrentActIndex
        });
    }

    public static List<ulong> GetNextActReadyPeers(RunState runState)
    {
        var ready = new List<ulong>();
        try
        {
            var actSync = RunManager.Instance?.ActChangeSynchronizer;
            if (actSync == null || ActChangeReadyPlayersField == null)
                return ready;
            if (ActChangeReadyPlayersField.GetValue(actSync) is not IList<bool> flags)
                return ready;
            for (int i = 0; i < runState.Players.Count && i < flags.Count; i++)
            {
                if (flags[i])
                    ready.Add(runState.Players[i].NetId);
            }
        }
        catch { }
        return ready;
    }

    public static bool CanVoteNextActNow(RunState runState)
    {
        if (runState.IsGameOver) return false;
        if (CombatManager.Instance?.IsInProgress == true) return false;
        if (runState.CurrentRoom?.RoomType != RoomType.Boss) return false;
        if (runState.Acts != null && runState.CurrentActIndex + 1 >= runState.Acts.Count) return false;
        var cur = runState.CurrentMapPoint;
        if (cur != null && cur.Children != null && cur.Children.Count > 0) return false;
        return true;
    }

    private bool IsRoomFinishedForAutoVote(RunState runState, Player botPlayer, string triggerSource)
    {
        var runMgr = RunManager.Instance;
        if (runMgr == null) return false;
        if (CombatManager.Instance?.IsInProgress == true) return false;
        if (PlayerChoiceTracker.Instance.GetPendingForPeer(botPlayer.NetId).Count > 0) return false;

        var room = runState.CurrentRoom;
        if (room is MerchantRoom)
            return false; // Never auto-leave shop while AI might still buy or remove cards.

        if (room is EventRoom)
        {
            var ev = runMgr.EventSynchronizer?.GetEventForPlayer(botPlayer);
            if (ev != null && !ev.IsFinished)
                return false;
        }

        if (room is RestSiteRoom)
        {
            var chosen = runMgr.RestSiteSynchronizer?.GetChosenOptionIndex(botPlayer.NetId);
            if (!chosen.HasValue && triggerSource != "rest_skip")
                return false;
        }

        if (room is TreasureRoom)
        {
            var relics = runMgr.TreasureRoomRelicSynchronizer?.CurrentRelics;
            if (relics != null && relics.Count > 0 && triggerSource != "treasure_pick")
                return false;
        }

        var rewardSnap = StateObserver.InspectRewardSet(botPlayer.NetId, null);
        if (rewardSnap != null && triggerSource != "claim_rewards" && triggerSource != "reward_skip")
        {
            // Only wait if there are still unselected Gold/Relic/Card rewards (an intentionally skipped potion shouldn't block).
            bool hasMajorUnselected = rewardSnap.Entries.Any(e => !e.Selected && !e.IsPotionReward);
            if (hasMajorUnselected)
                return false;
        }

        return true;
    }

    public bool TryAutoVoteSinglePath(ulong peerId, string triggerSource, out MapCoord? votedCoord)
    {
        votedCoord = null;
        if (!ModEntry.Config.AutoVoteSinglePath)
            return false;
        if (ActiveVirtualHost == null || !ActiveVirtualHost.HasVirtualPeer(peerId))
            return false;

        var runMgr = RunManager.Instance;
        var runState = GetCurrentRunState();
        if (runMgr == null || !runMgr.IsInProgress || runState == null || runState.IsGameOver)
            return false;

        var botPlayer = runState.GetPlayer(peerId);
        var mapSync = runMgr.MapSelectionSynchronizer;
        if (botPlayer == null || mapSync == null || runState.Map == null)
            return false;

        if (mapSync.GetVote(botPlayer).HasValue)
            return false;

        if (!IsRoomFinishedForAutoVote(runState, botPlayer, triggerSource))
            return false;

        IReadOnlyCollection<MapPoint>? candidates = runState.CurrentMapPoint != null
            ? runState.CurrentMapPoint.Children
            : runState.Map.startMapPoints;
        if (candidates == null || candidates.Count != 1)
            return false;

        var only = candidates.First();
        VoteMapCoord(peerId, only.coord.col, only.coord.row);
        votedCoord = only.coord;
        TeammateChatHub.Instance.AddSystemLog($"唯一路线 ({only.coord.col}, {only.coord.row}) [{only.PointType}]，已自动预选。");
        return true;
    }

    public bool TryAutoVoteSinglePathForAllBots(string triggerSource)
    {
        bool any = false;
        foreach (ulong botId in _bots.Keys.ToList())
        {
            try
            {
                if (TryAutoVoteSinglePath(botId, triggerSource, out _))
                    any = true;
            }
            catch { }
        }
        return any;
    }

    public bool TryAutoVoteNextAct(ulong peerId, string triggerSource)
    {
        if (!ModEntry.Config.AutoVoteSinglePath)
            return false;
        if (ActiveVirtualHost == null || !ActiveVirtualHost.HasVirtualPeer(peerId))
            return false;

        var runMgr = RunManager.Instance;
        var runState = GetCurrentRunState();
        if (runMgr == null || !runMgr.IsInProgress || runState == null || !CanVoteNextActNow(runState))
            return false;

        if (_autoNextActVotedActByPeer.TryGetValue(peerId, out int votedAct) && votedAct == runState.CurrentActIndex)
            return false;

        var botPlayer = runState.GetPlayer(peerId);
        if (botPlayer == null)
            return false;

        var readyPeers = GetNextActReadyPeers(runState);
        if (readyPeers.Contains(peerId))
            return false;

        // Require at least one human player to have clicked Proceed to Next Act first (never yank the human out of Boss rewards!).
        bool humanReady = readyPeers.Any(id => !IsVirtualPeer(id));
        if (!humanReady)
            return false;

        if (!IsRoomFinishedForAutoVote(runState, botPlayer, triggerSource))
            return false;

        VoteNextAct(peerId);
        TeammateChatHub.Instance.AddSystemLog($"房主已前往下一幕且 Boss 奖励已领完，自动跟投进入下一幕（Act {runState.CurrentActIndex + 2}）。");
        return true;
    }

    public bool TryAutoVoteNextActForAllBots(string triggerSource)
    {
        bool any = false;
        foreach (ulong botId in _bots.Keys.ToList())
        {
            try
            {
                if (TryAutoVoteNextAct(botId, triggerSource))
                    any = true;
            }
            catch { }
        }
        return any;
    }

    public void ChooseEventOption(ulong peerId, uint optionIndex)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        var evSync = RunManager.Instance?.EventSynchronizer
            ?? throw new InvalidOperationException("EventSynchronizer is not available.");

        if (evSync.IsShared)
        {
            uint pageIdx = EventSyncPageIndexField != null ? (uint)(EventSyncPageIndexField.GetValue(evSync) ?? 0U) : 0U;
            host.InjectMessageFromVirtualPeer(peerId, new VotedForSharedEventOptionMessage
            {
                optionIndex = optionIndex,
                pageIndex = pageIdx,
                location = runState.RunLocation
            });
        }
        else
        {
            host.InjectMessageFromVirtualPeer(peerId, new OptionIndexChosenMessage
            {
                type = OptionIndexType.Event,
                optionIndex = optionIndex,
                location = runState.RunLocation
            });
        }
    }

    public void ChooseRestSiteOption(ulong peerId, uint optionIndex)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        host.InjectMessageFromVirtualPeer(peerId, new OptionIndexChosenMessage
        {
            type = OptionIndexType.RestSite,
            optionIndex = optionIndex,
            location = runState.RunLocation
        });
    }

    public void SkipRestSite(ulong peerId)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        host.InjectMessageFromVirtualPeer(peerId, new RestSiteSkippedMessage
        {
            Location = runState.RunLocation
        });
    }

    public void PurchaseShopEntry(ulong peerId, uint entryId)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        host.InjectClassMessageFromVirtualPeer(peerId, new MerchantEntryPurchasedMessage
        {
            Location = runState.RunLocation,
            id = entryId
        });
    }

    public void SelectReward(ulong peerId, int setId, int rewardIndex)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        host.InjectClassMessageFromVirtualPeer(peerId, new RewardSelectedMessage
        {
            location = runState.RunLocation,
            setId = setId,
            rewardIndex = rewardIndex
        });
    }

    public void SkipRewardSet(ulong peerId, int setId)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        host.InjectClassMessageFromVirtualPeer(peerId, new RewardSetSkippedMessage
        {
            location = runState.RunLocation,
            setId = setId
        });
    }

    public void PickTreasureRelic(ulong peerId, int? relicIndex)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        var trSync = RunManager.Instance?.TreasureRoomRelicSynchronizer
            ?? throw new InvalidOperationException("TreasureRoomRelicSynchronizer is not available.");

        int round = TreasureCurrentRoundField != null ? (int)(TreasureCurrentRoundField.GetValue(trSync) ?? 0) : 0;
        SendEnqueueAction(host, peerId, runState, new NetPickRelicAction
        {
            relicIndex = relicIndex,
            roundIndex = round
        });
    }

    public void AnswerPlayerChoice(
        ulong peerId,
        uint choiceId,
        string choiceType,
        List<uint>? combatCardIds,
        List<string>? canonicalCardIds,
        List<int>? indexes,
        ulong? selectedPlayerId,
        uint? resumeActionId)
    {
        var host = RequireConnectedBot(peerId);
        var runState = RequireRunState();
        var player = RequireBotPlayer(runState, peerId);

        var tracked = PlayerChoiceTracker.Instance.GetChoice(peerId, choiceId);
        bool singleIndexSource = tracked?.Source is "CardSelectCmd.FromChooseACardScreen" or "CardReward.OnSelect";

        PlayerChoiceResult result;
        switch (choiceType.ToLowerInvariant())
        {
            case "combat_cards":
            case "combat_card":
            {
                if (combatCardIds == null)
                    throw new ArgumentException("combat_card_ids (or combat_card_id) is required for choice_type='combat_cards'. Pass [] explicitly only to skip a cancelable choice.");
                var cards = new List<CardModel>();
                foreach (uint cid in combatCardIds)
                {
                    if (!NetCombatCardDb.Instance.TryGetCard(cid, out var c) || c == null)
                        throw new ArgumentException($"Combat card ID {cid} not found.");
                    cards.Add(c);
                }
                result = PlayerChoiceResult.FromMutableCombatCards(cards);
                break;
            }
            case "canonical_cards":
            case "canonical_card":
            {
                // Safety fallback: if the choice actually expects DeckCard (e.g. Shop Card Removal / Deck Upgrade),
                // map canonical card IDs to the matching deck card automatically.
                if (tracked?.SuggestedType == PlayerChoiceType.DeckCard && tracked.CandidateCards.Count > 0)
                {
                    var reqIds = canonicalCardIds ?? new List<string>();
                    var matchedIdx = new List<int>();
                    foreach (string mid in reqIds)
                    {
                        var hit = tracked.CandidateCards.FirstOrDefault(c =>
                            !matchedIdx.Contains(c.Index) && (
                            string.Equals(c.ModelId, mid, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(c.ModelId, $"CARD.{mid}", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(c.Title, mid, StringComparison.OrdinalIgnoreCase)));
                        if (hit != null)
                            matchedIdx.Add(hit.Index);
                    }
                    if (reqIds.Count > 0 && matchedIdx.Count == 0)
                    {
                        string avail = string.Join(", ", tracked.CandidateCards.Select(c => $"[{c.Index}] {c.Title} ({c.ModelId})"));
                        throw new ArgumentException($"None of canonical_card_ids matched deck choice candidates. Available: {avail}");
                    }
                    result = PlayerChoiceResult.FromMutableDeckCards(ResolveDeckCardsFromIndices(player, tracked, matchedIdx));
                    break;
                }

                // Safety fallback: if the choice actually expects Index (e.g. FromChooseACardScreen / CardReward / FromSimpleGrid),
                // map canonical card IDs to candidate indexes automatically instead of throwing AsIndex() mismatch.
                if (tracked?.SuggestedType == PlayerChoiceType.Index && tracked.CandidateCards.Count > 0)
                {
                    var reqIds = canonicalCardIds ?? new List<string>();
                    var mapped = new List<int>();
                    foreach (string mid in reqIds)
                    {
                        var hit = tracked.CandidateCards.FirstOrDefault(c =>
                            string.Equals(c.ModelId, mid, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(c.ModelId, $"CARD.{mid}", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(c.Title, mid, StringComparison.OrdinalIgnoreCase));
                        if (hit != null)
                            mapped.Add(hit.Index);
                    }
                    if (reqIds.Count > 0 && mapped.Count == 0)
                    {
                        string avail = string.Join(", ", tracked.CandidateCards.Select(c => $"[{c.Index}] {c.Title} ({c.ModelId})"));
                        throw new ArgumentException($"None of canonical_card_ids matched choice candidates. Available: {avail}");
                    }
                    if (singleIndexSource)
                        result = mapped.Count == 0 ? PlayerChoiceResult.FromIndex(null) : PlayerChoiceResult.FromIndex(mapped[0]);
                    else
                        result = PlayerChoiceResult.FromIndexes(mapped);
                    break;
                }

                var cards = new List<CardModel>();
                foreach (string mid in canonicalCardIds ?? new List<string>())
                {
                    var card = ResolveCardModel(mid)
                        ?? throw new ArgumentException($"Canonical card '{mid}' not found.");
                    cards.Add(card);
                }
                result = PlayerChoiceResult.FromCanonicalCards(cards);
                break;
            }
            case "deck_cards":
            case "deck_card":
            {
                if (indexes == null)
                    throw new ArgumentException("indexes (or index) is required for choice_type='deck_cards'.");
                result = PlayerChoiceResult.FromMutableDeckCards(
                    ResolveDeckCardsFromIndices(player, tracked, indexes));
                break;
            }
            case "indexes":
            case "index":
            {
                if (indexes == null)
                    throw new ArgumentException("indexes (e.g. [0]) or index (e.g. 0) is required for choice_type='indexes'. Pass indexes: [] explicitly only to skip a cancelable choice.");
                var idxList = indexes;
                if (idxList.Count == 0 && tracked != null && !tracked.Cancelable && tracked.MinSelect > 0)
                    throw new ArgumentException($"Choice #{choiceId} ({tracked.Source}) cannot be skipped; provide at least {tracked.MinSelect} index(es).");

                // Safety fallback: if the choice actually expects DeckCard (e.g. FromDeckGeneric / FromDeckForRemoval),
                // automatically resolve to FromMutableDeckCards instead of throwing AsDeckCards() type mismatch!
                if (tracked?.SuggestedType == PlayerChoiceType.DeckCard)
                {
                    result = PlayerChoiceResult.FromMutableDeckCards(
                        ResolveDeckCardsFromIndices(player, tracked, idxList));
                    break;
                }

                if (singleIndexSource)
                    result = idxList.Count == 0 ? PlayerChoiceResult.FromIndex(null) : PlayerChoiceResult.FromIndex(idxList[0]);
                else if (idxList.Count == 1 && choiceType.Equals("index", StringComparison.OrdinalIgnoreCase))
                    result = PlayerChoiceResult.FromIndex(idxList[0]);
                else
                    result = PlayerChoiceResult.FromIndexes(idxList);
                break;
            }
            case "player":
            case "player_id":
            {
                result = PlayerChoiceResult.FromPlayerId(selectedPlayerId);
                break;
            }
            default:
                throw new ArgumentException($"Unsupported choice_type '{choiceType}'. Use: combat_cards, canonical_cards, deck_cards, indexes, or player_id.");
        }

        uint? actionToResume = resumeActionId ?? tracked?.ActionId ?? PlayerChoiceTracker.Instance.GetPausedActionId(peerId);
        var locationSnapshot = runState.RunLocation;

        host.InjectMessageFromVirtualPeer(peerId, new PlayerChoiceMessage
        {
            choiceId = choiceId,
            result = result.ToNetData()
        });

        if (actionToResume.HasValue)
        {
            uint aid = actionToResume.Value;
            // Post resume onto next main-thread tick so PlayerChoiceSynchronizer fulfills WaitForRemoteChoice
            // and the paused GameAction transitions cleanly into WaitingToResume before receiving resume.
            MainThreadDispatcher.Post(() =>
            {
                if (ActiveVirtualHost != null && ActiveVirtualHost.HasVirtualPeer(peerId))
                {
                    ActiveVirtualHost.InjectMessageFromVirtualPeer(peerId, new RequestResumeActionAfterPlayerChoiceMessage
                    {
                        actionId = aid,
                        location = locationSnapshot
                    });
                }
            });

            // Safety fallback: if the action was still continuing its async state machine on tick 1, resend once if still paused.
            Task.Delay(120).ContinueWith(_ =>
            {
                MainThreadDispatcher.Post(() =>
                {
                    if (ActiveVirtualHost != null && ActiveVirtualHost.HasVirtualPeer(peerId) &&
                        PlayerChoiceTracker.Instance.GetPausedActionId(peerId) == aid)
                    {
                        ActiveVirtualHost.InjectMessageFromVirtualPeer(peerId, new RequestResumeActionAfterPlayerChoiceMessage
                        {
                            actionId = aid,
                            location = locationSnapshot
                        });
                    }
                });
            });
        }

        PlayerChoiceTracker.Instance.OnChoiceResolved(peerId, choiceId);

        // If this choice occurred during EndTurnPhaseOne (e.g. Retain selection), check if we can now confirm enemy turn.
        var cmNow = CombatManager.Instance;
        if (cmNow != null && cmNow.IsInProgress && cmNow.AllPlayersReadyToEndTurn() && !cmNow.IsEnemyTurnStarted)
        {
            MainThreadDispatcher.Post(() => TrySendReadyToBeginEnemyTurn(peerId));
        }
    }

    public void SendReaction(ulong peerId, string reactionName, float x, float y)
    {
        var host = RequireConnectedBot(peerId);
        if (!Enum.TryParse<ReactionType>(reactionName, ignoreCase: true, out var rtype) || rtype == ReactionType.None)
            throw new ArgumentException($"Unknown reaction '{reactionName}'. Valid: {string.Join(", ", Enum.GetNames<ReactionType>())}");

        host.InjectMessageFromVirtualPeer(peerId, new ReactionMessage
        {
            type = rtype,
            normalizedPosition = new Vector2(Math.Clamp(x, 0f, 1f), Math.Clamp(y, 0f, 1f))
        });
    }

    public ulong ResolveDefaultPeerId(ulong? peerId)
    {
        if (peerId.HasValue) return peerId.Value;
        var first = _bots.Keys.OrderBy(k => k).FirstOrDefault();
        if (first == 0)
            throw new InvalidOperationException("No virtual teammate is connected. Call sts2_teammate_join first.");
        return first;
    }

    // ==================== Helpers ====================

    private static List<CardModel> ResolveDeckCardsFromIndices(Player player, PendingBotChoice? tracked, List<int> idxList)
    {
        var deck = player.Deck.Cards;
        var cards = new List<CardModel>(idxList.Count);
        foreach (int idx in idxList)
        {
            int deckIdx = idx;
            if (tracked != null && tracked.CandidateCards.Count > 0)
            {
                var cand = tracked.CandidateCards.FirstOrDefault(c => c.Index == idx);
                if (cand?.DeckIndex is int mappedDeckIdx)
                    deckIdx = mappedDeckIdx;
            }
            if (deckIdx < 0 || deckIdx >= deck.Count)
                throw new ArgumentOutOfRangeException(nameof(idxList), $"Deck index {deckIdx} (from candidate index {idx}) out of range (0..{deck.Count - 1}).");
            cards.Add(deck[deckIdx]);
        }
        return cards;
    }

    private void SendEnqueueAction(VirtualPeerNetHost host, ulong peerId, RunState runState, INetAction action)
    {
        host.InjectMessageFromVirtualPeer(peerId, new RequestEnqueueActionMessage
        {
            location = runState.RunLocation,
            action = action
        });
        NotifyStateChanged($"action:{peerId}:{action.GetType().Name}");
    }

    private void EnsureActiveHost()
    {
        if (ActiveVirtualHost != null && ActiveHostService != null)
            return;

        if (RunManager.Instance?.NetService is NetHostGameService hostSvc)
        {
            AttachToHostService(hostSvc);
            if (ActiveVirtualHost != null) return;
        }

        throw new InvalidOperationException("No active multiplayer host session. Host a multiplayer lobby in Slay the Spire 2 first.");
    }

    private VirtualPeerNetHost RequireConnectedBot(ulong peerId)
    {
        EnsureActiveHost();
        if (!ActiveVirtualHost!.HasVirtualPeer(peerId))
            throw new InvalidOperationException($"Virtual teammate {peerId} is not connected.");
        return ActiveVirtualHost;
    }

    private static RunState RequireRunState() =>
        GetCurrentRunState() ?? throw new InvalidOperationException("No run is currently in progress.");

    private static Player RequireBotPlayer(RunState runState, ulong peerId) =>
        runState.GetPlayer(peerId) ?? throw new InvalidOperationException($"Player {peerId} not found in current RunState.");

    private ulong AllocateNextBotPeerId()
    {
        ulong candidate = BotPeerIdBase;
        while (_bots.ContainsKey(candidate) || (ActiveVirtualHost?.ConnectedPeerIds.Contains(candidate) == true))
            candidate++;
        return candidate;
    }

    public static IReadOnlyList<string> GetAvailableCharacterIds() =>
        ModelDb.AllCharacters.Select(c => c.Id.Entry).ToList();

    private static CharacterModel? ResolveCharacter(string query)
    {
        string q = query.Trim();
        return ModelDb.AllCharacters.FirstOrDefault(c =>
            string.Equals(c.Id.Entry, q, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Id.ToString(), q, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Title?.GetFormattedText(), q, StringComparison.OrdinalIgnoreCase));
    }

    private static CardModel? ResolveCardModel(string query)
    {
        string q = query.Trim();
        return ModelDb.AllCards.FirstOrDefault(c =>
            string.Equals(c.Id.Entry, q, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Id.ToString(), q, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Title, q, StringComparison.OrdinalIgnoreCase));
    }
}
