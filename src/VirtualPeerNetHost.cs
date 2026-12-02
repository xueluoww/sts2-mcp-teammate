using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Connection;
using MegaCrit.Sts2.Core.Multiplayer.Messages;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Checksums;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2McpTeammate;

/// <summary>
/// Decorator around the game's real NetHost (SteamHost or ENetHost) that hosts
/// in-memory virtual local teammates alongside any real remote players.
/// </summary>
public sealed class VirtualPeerNetHost : NetHost
{
    private readonly NetHost _inner;
    private readonly INetHostHandler _hostHandler;
    private readonly NetHostGameService _hostService;
    private readonly HashSet<ulong> _virtualPeerIds = new();
    private readonly PacketReader _inspectReader = new();
    private readonly PacketWriter _replyWriter = new();
    private readonly NetMessageBus _codecBus;

    public NetHost InnerHost => _inner;
    public NetHostGameService HostService => _hostService;
    public IReadOnlyCollection<ulong> VirtualPeerIds => _virtualPeerIds;

    public VirtualPeerNetHost(NetHost inner, INetHostHandler handler, NetHostGameService hostService)
        : base(handler)
    {
        _inner = inner;
        _hostHandler = handler;
        _hostService = hostService;
        _codecBus = new NetMessageBus(_inspectReader, _replyWriter);
    }

    public override bool IsConnected => _inner.IsConnected;
    public override ulong NetId => _inner.NetId;

    public override IEnumerable<ulong> ConnectedPeerIds =>
        _inner.ConnectedPeerIds.Concat(_virtualPeerIds);

    public override string? GetRawLobbyIdentifier() => _inner.GetRawLobbyIdentifier();

    public override void SetHostIsClosed(bool isClosed) => _inner.SetHostIsClosed(isClosed);

    public override void Update()
    {
        MainThreadDispatcher.Drain();
        _inner.Update();
    }

    public override void StopHost(NetError reason, bool now)
    {
        var bots = _virtualPeerIds.ToList();
        _virtualPeerIds.Clear();
        VirtualTeammateManager.Instance.OnHostStopped(this, bots);
        _inner.StopHost(reason, now);
    }

    public override void DisconnectClient(ulong peerId, NetError reason, bool now, string? debugReason = null)
    {
        if (_virtualPeerIds.Remove(peerId))
        {
            VirtualTeammateManager.Instance.OnVirtualPeerDisconnected(peerId);
            _hostHandler.OnPeerDisconnected(peerId, new NetErrorInfo(reason, selfInitiated: false));
            return;
        }

        _inner.DisconnectClient(peerId, reason, now, debugReason);
    }

    public override void SendMessageToClient(ulong peerId, byte[] bytes, int length, NetTransferMode mode, int channel)
    {
        if (_virtualPeerIds.Contains(peerId))
        {
            HandleOutboundPacketToVirtualPeer(peerId, bytes, length, mode, channel);
            return;
        }

        _inner.SendMessageToClient(peerId, bytes, length, mode, channel);
    }

    public override void SendMessageToAll(byte[] bytes, int length, NetTransferMode mode, int channel)
    {
        _inner.SendMessageToAll(bytes, length, mode, channel);

        if (_virtualPeerIds.Count > 0)
        {
            var copy = new byte[length];
            Buffer.BlockCopy(bytes, 0, copy, 0, length);
            foreach (ulong botId in _virtualPeerIds.ToList())
            {
                HandleOutboundPacketToVirtualPeer(botId, copy, length, mode, channel);
            }
        }
    }

    public bool HasVirtualPeer(ulong peerId) => _virtualPeerIds.Contains(peerId);

    /// <summary>
    /// Connects a new virtual peer into NetHostGameService and completes HandshakeManager.
    /// </summary>
    public void ConnectVirtualPeer(ulong botPeerId)
    {
        if (!_virtualPeerIds.Add(botPeerId))
            return;

        Log.Info($"[{ModEntry.ModId}] Connecting virtual peer {botPeerId} to host {_inner.NetId}", 0);

        // Triggers NetHostGameService.OnPeerConnected -> HandshakeManager.BeginHandshakeFor(botPeerId)
        // which sends a handshake packet to us -> HandleOutboundPacketToVirtualPeer auto-replies.
        _hostHandler.OnPeerConnected(botPeerId);
    }

    /// <summary>
    /// Serializes a game INetMessage from a virtual peer and delivers it into NetHostGameService.
    /// Must be called on the Godot main thread.
    /// </summary>
    public void InjectMessageFromVirtualPeer<T>(ulong botPeerId, T message) where T : struct, INetMessage
    {
        if (!_virtualPeerIds.Contains(botPeerId))
            throw new InvalidOperationException($"Virtual peer {botPeerId} is not connected.");

        byte[] raw = _codecBus.SerializeMessage(botPeerId, message, out int len);
        var payload = new byte[len];
        Buffer.BlockCopy(raw, 0, payload, 0, len);

        int channel = message.Mode.ToChannelId();
        _hostHandler.OnPacketReceived(botPeerId, payload, message.Mode, channel);
    }

    public void InjectClassMessageFromVirtualPeer<T>(ulong botPeerId, T message) where T : class, INetMessage
    {
        if (!_virtualPeerIds.Contains(botPeerId))
            throw new InvalidOperationException($"Virtual peer {botPeerId} is not connected.");

        byte[] raw = _codecBus.SerializeMessage(botPeerId, message, out int len);
        var payload = new byte[len];
        Buffer.BlockCopy(raw, 0, payload, 0, len);

        int channel = message.Mode.ToChannelId();
        _hostHandler.OnPacketReceived(botPeerId, payload, message.Mode, channel);
    }

    private void HandleOutboundPacketToVirtualPeer(ulong botPeerId, byte[] bytes, int length, NetTransferMode mode, int channel)
    {
        try
        {
            // Check if HandshakeManager is waiting for this virtual peer's handshake response.
            if (VirtualTeammateManager.Instance.IsPeerHandshaking(_hostService, botPeerId))
            {
                var writer = new PacketWriter();
                HandshakeManager.WriteHandshakeMessage(botPeerId, PeerVersionInfo.LocalDefault(), writer);
                var reply = new byte[writer.BytePosition];
                Buffer.BlockCopy(writer.Buffer, 0, reply, 0, reply.Length);

                // Defer by one tick/callback so NetHostGameService finishes sending first.
                MainThreadDispatcher.Post(() =>
                {
                    if (_virtualPeerIds.Contains(botPeerId))
                    {
                        _hostHandler.OnPacketReceived(botPeerId, reply, NetTransferMode.Reliable, NetTransferMode.Reliable.ToChannelId());
                    }
                });
                return;
            }

            var buf = new byte[length];
            Buffer.BlockCopy(bytes, 0, buf, 0, length);

            if (!_codecBus.TryDeserializeMessage(buf, out INetMessage? msg, out ulong? senderId) || msg == null)
                return;

            switch (msg)
            {
                case HeartbeatRequestMessage hb:
                {
                    var resp = new HeartbeatResponseMessage
                    {
                        counter = hb.counter,
                        isLoading = false
                    };
                    MainThreadDispatcher.Post(() =>
                    {
                        if (_virtualPeerIds.Contains(botPeerId))
                            InjectMessageFromVirtualPeer(botPeerId, resp);
                    });
                    break;
                }

                case ChecksumDataMessage chk:
                {
                    // Echo the exact same local checksum because the virtual peer shares the host's deterministic RunState.
                    var echo = new ChecksumDataMessage { checksumData = chk.checksumData };
                    MainThreadDispatcher.Post(() =>
                    {
                        if (_virtualPeerIds.Contains(botPeerId))
                            InjectMessageFromVirtualPeer(botPeerId, echo);
                    });
                    break;
                }

                case SyncPlayerDataMessage:
                {
                    // Host initiated pre-combat sync; ensure this virtual peer replies with its serialized player.
                    MainThreadDispatcher.Post(() =>
                    {
                        VirtualTeammateManager.Instance.TryReplyCombatSyncForPeer(botPeerId);
                    });
                    break;
                }

                case ActionEnqueuedMessage aem when aem.action is NetReadyToBeginEnemyTurnAction && aem.playerId != botPeerId:
                {
                    // Host/another player confirmed EndTurnPhaseOne -> auto-confirm for virtual teammate so enemy turn begins.
                    MainThreadDispatcher.Post(() =>
                    {
                        VirtualTeammateManager.Instance.TrySendReadyToBeginEnemyTurn(botPeerId);
                    });
                    VirtualTeammateManager.Instance.OnMessageDeliveredToVirtualPeer(botPeerId, msg, senderId ?? _inner.NetId);
                    break;
                }

                default:
                    VirtualTeammateManager.Instance.OnMessageDeliveredToVirtualPeer(botPeerId, msg, senderId ?? _inner.NetId);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Error processing packet for virtual peer {botPeerId}: {ex}", 0);
        }
    }
}
