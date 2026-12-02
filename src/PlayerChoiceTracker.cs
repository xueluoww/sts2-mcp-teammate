using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Models;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;

namespace Sts2McpTeammate;

public sealed class PendingBotChoice
{
    public ulong PeerId { get; init; }
    public uint ChoiceId { get; init; }
    public uint? ActionId { get; set; }
    public string Source { get; set; } = "unknown";
    public string? Prompt { get; set; }
    public int MinSelect { get; set; } = 1;
    public int MaxSelect { get; set; } = 1;
    public bool Cancelable { get; set; }
    public PlayerChoiceType SuggestedType { get; set; } = PlayerChoiceType.CombatCard;
    public List<CandidateCardInfo> CandidateCards { get; init; } = new();
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class CandidateCardInfo
{
    public int Index { get; init; }
    public int? DeckIndex { get; init; }
    public uint? CombatCardId { get; init; }
    public string ModelId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public int UpgradeLevel { get; init; }
    public string Pile { get; init; } = "";
}

/// <summary>
/// Tracks async PlayerChoice requests targeting virtual teammates so Antigravity
/// can inspect the exact selectable cards/options and respond via sts2_answer_choice.
/// </summary>
public sealed class PlayerChoiceTracker
{
    public static PlayerChoiceTracker Instance { get; } = new();

    private readonly ConcurrentDictionary<(ulong PeerId, uint ChoiceId), PendingBotChoice> _pending = new();
    private readonly ConcurrentDictionary<ulong, PendingChoiceHint> _latestHints = new();
    private readonly ConcurrentDictionary<ulong, uint> _pausedActionByPeer = new();

    public void RecordPausedAction(ulong peerId, uint actionId)
    {
        if (!VirtualTeammateManager.Instance.IsVirtualPeer(peerId))
            return;

        _pausedActionByPeer[peerId] = actionId;

        // Backfill any already-reserved pending choice that is missing ActionId.
        var latest = _pending.Values
            .Where(p => p.PeerId == peerId && !p.ActionId.HasValue)
            .OrderByDescending(p => p.ChoiceId)
            .FirstOrDefault();
        if (latest != null)
            latest.ActionId = actionId;
    }

    public void ClearPausedAction(uint actionId)
    {
        foreach (var kv in _pausedActionByPeer)
        {
            if (kv.Value == actionId)
                _pausedActionByPeer.TryRemove(kv.Key, out _);
        }
    }

    public uint? GetPausedActionId(ulong peerId) =>
        _pausedActionByPeer.TryGetValue(peerId, out uint aid) ? aid : null;

    private sealed class PendingChoiceHint
    {
        public uint? ActionId { get; init; }
        public string Source { get; init; } = "unknown";
        public string? Prompt { get; init; }
        public int MinSelect { get; init; } = 1;
        public int MaxSelect { get; init; } = 1;
        public bool Cancelable { get; init; }
        public PlayerChoiceType SuggestedType { get; init; } = PlayerChoiceType.CombatCard;
        public List<CandidateCardInfo> Candidates { get; init; } = new();
        public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    }

    public void RecordSelectionHint(
        ulong peerId,
        PlayerChoiceContext? context,
        string source,
        string? prompt,
        int minSelect,
        int maxSelect,
        bool cancelable,
        PlayerChoiceType suggestedType,
        IEnumerable<CardModel>? candidateCards)
    {
        if (!VirtualTeammateManager.Instance.IsVirtualPeer(peerId))
            return;

        uint? actionId = null;
        if (context is GameActionPlayerChoiceContext gac)
            actionId = gac.Action?.Id;

        var list = new List<CandidateCardInfo>();
        IReadOnlyList<CardModel>? playerDeck = null;
        if (suggestedType == PlayerChoiceType.DeckCard)
        {
            playerDeck = VirtualTeammateManager.GetCurrentRunState()?.GetPlayer(peerId)?.Deck?.Cards;
        }

        if (candidateCards != null)
        {
            int idx = 0;
            foreach (var card in candidateCards)
            {
                if (card == null) continue;
                uint? combatId = null;
                if (NetCombatCardDb.Instance.TryGetCardId(card, out uint cid))
                    combatId = cid;

                int? deckIndex = null;
                if (playerDeck != null)
                {
                    for (int d = 0; d < playerDeck.Count; d++)
                    {
                        if (ReferenceEquals(playerDeck[d], card))
                        {
                            deckIndex = d;
                            break;
                        }
                    }
                }

                list.Add(new CandidateCardInfo
                {
                    Index = idx++,
                    DeckIndex = deckIndex,
                    CombatCardId = combatId,
                    ModelId = card.Id.ToString(),
                    Title = card.Title ?? card.Id.Entry,
                    Description = SafeCardDesc(card),
                    UpgradeLevel = card.CurrentUpgradeLevel,
                    Pile = card.Pile?.Type.ToString() ?? "None"
                });
            }
        }

        var hint = new PendingChoiceHint
        {
            ActionId = actionId,
            Source = source,
            Prompt = prompt,
            MinSelect = minSelect,
            MaxSelect = maxSelect,
            Cancelable = cancelable,
            SuggestedType = suggestedType,
            Candidates = list
        };

        _latestHints[peerId] = hint;

        // If a choiceId was already reserved just before this hint, enrich it.
        var latest = _pending.Values
            .Where(p => p.PeerId == peerId)
            .OrderByDescending(p => p.ChoiceId)
            .FirstOrDefault();
        if (latest != null && latest.CandidateCards.Count == 0 && (DateTimeOffset.UtcNow - latest.CreatedAtUtc).TotalSeconds < 2)
        {
            latest.ActionId ??= hint.ActionId;
            latest.Source = hint.Source;
            latest.Prompt = hint.Prompt;
            latest.MinSelect = hint.MinSelect;
            latest.MaxSelect = hint.MaxSelect;
            latest.Cancelable = hint.Cancelable;
            latest.SuggestedType = hint.SuggestedType;
            latest.CandidateCards.AddRange(hint.Candidates);
        }
    }

    public void OnChoiceIdReserved(Player player, uint choiceId)
    {
        if (player == null || !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
            return;

        ulong peerId = player.NetId;
        _latestHints.TryRemove(peerId, out var hint);
        bool hintFresh = hint != null && (DateTimeOffset.UtcNow - hint.CreatedAtUtc).TotalSeconds < 3;

        uint? resolvedActionId = (hintFresh ? hint!.ActionId : null) ?? GetPausedActionId(peerId);

        var entry = new PendingBotChoice
        {
            PeerId = peerId,
            ChoiceId = choiceId,
            ActionId = resolvedActionId,
            Source = hintFresh ? hint!.Source : "reserved_choice",
            Prompt = hintFresh ? hint!.Prompt : null,
            MinSelect = hintFresh ? hint!.MinSelect : 1,
            MaxSelect = hintFresh ? hint!.MaxSelect : 1,
            Cancelable = hintFresh && hint!.Cancelable,
            SuggestedType = hintFresh ? hint!.SuggestedType : PlayerChoiceType.CombatCard,
            CandidateCards = hintFresh ? new List<CandidateCardInfo>(hint!.Candidates) : new List<CandidateCardInfo>()
        };

        // Fallback: if no explicit candidate list was captured during active combat, populate hand cards.
        bool inCombat = MegaCrit.Sts2.Core.Combat.CombatManager.Instance?.IsInProgress == true;
        if (entry.CandidateCards.Count == 0 && inCombat && player.PlayerCombatState?.Hand?.Cards != null)
        {
            int idx = 0;
            foreach (var c in player.PlayerCombatState.Hand.Cards)
            {
                uint? combatId = null;
                if (NetCombatCardDb.Instance.TryGetCardId(c, out uint cid))
                    combatId = cid;
                entry.CandidateCards.Add(new CandidateCardInfo
                {
                    Index = idx++,
                    CombatCardId = combatId,
                    ModelId = c.Id.ToString(),
                    Title = c.Title ?? c.Id.Entry,
                    Description = SafeCardDesc(c),
                    UpgradeLevel = c.CurrentUpgradeLevel,
                    Pile = "Hand"
                });
            }
        }

        _pending[(peerId, choiceId)] = entry;
        VirtualTeammateManager.Instance.NotifyStateChanged($"pending_choice:{peerId}:{choiceId}");
    }

    public void OnChoiceResolved(ulong peerId, uint choiceId)
    {
        if (_pending.TryRemove((peerId, choiceId), out _))
            VirtualTeammateManager.Instance.NotifyStateChanged($"choice_resolved:{peerId}:{choiceId}");
    }

    public IReadOnlyList<PendingBotChoice> GetPendingForPeer(ulong peerId) =>
        _pending.Values.Where(p => p.PeerId == peerId).OrderBy(p => p.ChoiceId).ToList();

    public IReadOnlyList<PendingBotChoice> GetAllPending() =>
        _pending.Values.OrderBy(p => p.PeerId).ThenBy(p => p.ChoiceId).ToList();

    public PendingBotChoice? GetChoice(ulong peerId, uint choiceId) =>
        _pending.TryGetValue((peerId, choiceId), out var item) ? item : null;

    public void Clear()
    {
        _pending.Clear();
        _latestHints.Clear();
        _pausedActionByPeer.Clear();
    }

    private static string SafeCardDesc(CardModel card)
    {
        try
        {
            return card.GetDescriptionForPile(card.Pile?.Type ?? PileType.None, null) ?? "";
        }
        catch
        {
            return "";
        }
    }
}
