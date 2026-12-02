using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Models;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Platform.Steam;
using MegaCrit.Sts2.Core.Rewards;

namespace Sts2McpTeammate;

public static class HarmonyPatches
{
    public static void Apply(Harmony harmony)
    {
        PatchSafe(harmony, typeof(NetHostGameService), "StartENetHost",
            postfix: nameof(OnHostStarted));
        PatchSafe(harmony, typeof(NetHostGameService), "StartSteamHost",
            postfix: nameof(OnSteamHostStarted));

        PatchAllCtors(harmony, typeof(StartRunLobby), nameof(OnStartRunLobbyCreated));
        PatchAllCtors(harmony, typeof(LoadRunLobby), nameof(OnLoadRunLobbyCreated));

        PatchSafe(harmony, typeof(PlatformUtil), "GetPlayerName",
            prefix: nameof(PrefixGetPlayerName));
        PatchSafe(harmony, typeof(PlatformUtil), "GetPlayerNameRaw",
            prefix: nameof(PrefixGetPlayerName));

        PatchSafe(harmony, typeof(CombatStateSynchronizer), "StartSync",
            postfix: nameof(OnCombatStateSyncStarted));
        PatchSafe(harmony, typeof(CombatManager), "SetReadyToBeginEnemyTurn",
            postfix: nameof(OnPlayerReadyToBeginEnemyTurn));
        PatchSafe(harmony, typeof(ActionQueueSynchronizer), "SetCombatState",
            postfix: nameof(OnActionQueueCombatStateChanged));

        PatchSafe(harmony, typeof(PlayerChoiceSynchronizer), "ReserveChoiceId",
            postfix: nameof(OnReserveChoiceId));
        PatchSafe(harmony, typeof(PlayerChoiceSynchronizer), "OnReceivePlayerChoice",
            postfix: nameof(OnReceivePlayerChoice));
        PatchSafe(harmony, typeof(ActionQueueSet), "PauseActionForPlayerChoice",
            postfix: nameof(OnActionPausedForChoice));
        PatchSafe(harmony, typeof(ActionQueueSet), "ResumeActionWithoutSynchronizing",
            postfix: nameof(OnActionResumedWithoutSync));

        PatchSafe(harmony, typeof(CardSelectCmd), "FromHand",
            prefix: nameof(PrefixCardSelectFromHand));
        PatchSafe(harmony, typeof(CardSelectCmd), "FromHandForDiscard",
            prefix: nameof(PrefixCardSelectFromHandForDiscard));
        PatchSafe(harmony, typeof(CardSelectCmd), "FromHandForUpgrade",
            prefix: nameof(PrefixCardSelectFromHandForUpgrade));
        PatchSafe(harmony, typeof(CardSelectCmd), "FromSimpleGrid",
            prefix: nameof(PrefixCardSelectFromSimpleGrid));
        PatchSafe(harmony, typeof(CardSelectCmd), "FromSimpleGridForRewards",
            prefix: nameof(PrefixCardSelectFromSimpleGridForRewards));
        PatchSafe(harmony, typeof(CardSelectCmd), "FromChooseACardScreen",
            prefix: nameof(PrefixCardSelectFromChooseACard));
        PatchByParamCount(harmony, typeof(CardSelectCmd), "FromCombatPile", 4,
            prefix: nameof(PrefixCardSelectFromCombatPile4));
        PatchByParamCount(harmony, typeof(CardSelectCmd), "FromCombatPile", 5,
            prefix: nameof(PrefixCardSelectFromCombatPile5));
        PatchSafe(harmony, typeof(CardSelectCmd), "FromDeckForUpgrade",
            prefix: nameof(PrefixCardSelectFromDeck));
        PatchSafe(harmony, typeof(CardSelectCmd), "FromDeckForTransformation",
            prefix: nameof(PrefixCardSelectFromDeck));
        PatchSafe(harmony, typeof(CardSelectCmd), "FromDeckForRemoval",
            prefix: nameof(PrefixCardSelectFromDeckFiltered));
        PatchSafe(harmony, typeof(CardSelectCmd), "FromDeckGeneric",
            prefix: nameof(PrefixCardSelectFromDeckFiltered));
        PatchSafe(harmony, typeof(CardReward), "OnSelect",
            prefix: nameof(PrefixCardRewardOnSelect));

        PatchSafe(harmony, typeof(NGame), "_Ready",
            postfix: nameof(OnGameReady));
        PatchSafe(harmony, typeof(NGame), "_ExitTree",
            postfix: nameof(OnGameExitTree));
        PatchSafe(harmony, typeof(NGame), "_Input",
            prefix: nameof(PrefixGameInput));
        PatchSafe(harmony, typeof(NMainMenu), "_Ready",
            postfix: nameof(OnMainMenuReady));

        PatchSafe(harmony, typeof(MapSelectionSynchronizer), "OnLocalPlayerVotedFor",
            postfix: nameof(OnMapVoteChanged));
        PatchSafe(harmony, typeof(MapSelectionSynchronizer), "PlayerVotedForMapCoord",
            postfix: nameof(OnMapVoteChanged));
        PatchSafe(harmony, typeof(ActChangeSynchronizer), "OnPlayerReady",
            postfix: nameof(OnActChangePlayerReady));
        PatchSafe(harmony, typeof(EventSynchronizer), "PlayerVotedForSharedOptionIndex",
            postfix: nameof(OnSharedEventVoteChanged));
        PatchSafe(harmony, typeof(EventSynchronizer), "ChooseLocalOption",
            postfix: nameof(OnSharedEventVoteChanged));
        PatchSafe(harmony, typeof(TreasureRoomRelicSynchronizer), "OnPicked",
            postfix: nameof(OnTreasureVoteChanged));
        PatchSafe(harmony, typeof(TreasureRoomRelicSynchronizer), "PickRelicLocally",
            postfix: nameof(OnTreasureVoteChanged));
        PatchSafe(harmony, typeof(TreasureRoomRelicSynchronizer), "SkipRelicLocally",
            postfix: nameof(OnTreasureVoteChanged));
        PatchSafe(harmony, typeof(SteamPlatformUtilStrategy), "TryOpenInviteDialog",
            prefix: nameof(PrefixTryOpenInviteDialog),
            finalizer: nameof(FinalizerTryOpenInviteDialog));

        Log.Info($"[{ModEntry.ModId}] Harmony patches installed.", 0);
    }

    private static void PatchSafe(Harmony harmony, Type targetType, string methodName, string? prefix = null, string? postfix = null, string? finalizer = null)
    {
        try
        {
            var methods = targetType.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(m => m.Name == methodName)
                .ToList();
            if (methods.Count == 0)
            {
                Log.Warn($"[{ModEntry.ModId}] Patch target not found: {targetType.Name}.{methodName}", 0);
                return;
            }

            foreach (var m in methods)
            {
                harmony.Patch(
                    m,
                    prefix: prefix != null ? new HarmonyMethod(typeof(HarmonyPatches), prefix) : null,
                    postfix: postfix != null ? new HarmonyMethod(typeof(HarmonyPatches), postfix) : null,
                    finalizer: finalizer != null ? new HarmonyMethod(typeof(HarmonyPatches), finalizer) : null);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Failed patching {targetType.Name}.{methodName}: {ex.Message}", 0);
        }
    }

    private static void PatchByParamCount(Harmony harmony, Type targetType, string methodName, int paramCount, string? prefix = null, string? postfix = null)
    {
        try
        {
            var methods = targetType.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(m => m.Name == methodName && m.GetParameters().Length == paramCount)
                .ToList();
            if (methods.Count == 0)
            {
                Log.Warn($"[{ModEntry.ModId}] Patch target not found: {targetType.Name}.{methodName}({paramCount} params)", 0);
                return;
            }

            foreach (var m in methods)
            {
                harmony.Patch(
                    m,
                    prefix: prefix != null ? new HarmonyMethod(typeof(HarmonyPatches), prefix) : null,
                    postfix: postfix != null ? new HarmonyMethod(typeof(HarmonyPatches), postfix) : null);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Failed patching {targetType.Name}.{methodName}({paramCount}): {ex.Message}", 0);
        }
    }

    private static void PatchAllCtors(Harmony harmony, Type targetType, string postfix)
    {
        try
        {
            foreach (var ctor in targetType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                harmony.Patch(ctor, postfix: new HarmonyMethod(typeof(HarmonyPatches), postfix));
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[{ModEntry.ModId}] Failed patching ctors of {targetType.Name}: {ex.Message}", 0);
        }
    }

    // ---- NetHostGameService hooks ----

    private static void OnHostStarted(NetHostGameService __instance)
    {
        MainThreadDispatcher.CaptureMainThread();
        VirtualTeammateManager.Instance.AttachToHostService(__instance);
    }

    private static void OnSteamHostStarted(NetHostGameService __instance, ref Task<NetErrorInfo?> __result)
    {
        MainThreadDispatcher.CaptureMainThread();
        if (__result == null)
        {
            VirtualTeammateManager.Instance.AttachToHostService(__instance);
            return;
        }

        __result = WrapSteamStart(__instance, __result);
    }

    private static async Task<NetErrorInfo?> WrapSteamStart(NetHostGameService hostService, Task<NetErrorInfo?> original)
    {
        var err = await original;
        if (err == null)
            VirtualTeammateManager.Instance.AttachToHostService(hostService);
        return err;
    }

    // ---- Lobby hooks ----

    private static void OnStartRunLobbyCreated(StartRunLobby __instance)
    {
        MainThreadDispatcher.CaptureMainThread();
        VirtualTeammateManager.Instance.RegisterStartLobby(__instance);
    }

    private static void OnLoadRunLobbyCreated(LoadRunLobby __instance)
    {
        MainThreadDispatcher.CaptureMainThread();
        VirtualTeammateManager.Instance.RegisterLoadLobby(__instance);
    }

    // ---- Display name override for virtual peers ----

    private static bool PrefixGetPlayerName(ulong playerId, ref string __result)
    {
        if (VirtualTeammateManager.Instance.TryGetBotName(playerId, out var name))
        {
            __result = name;
            return false;
        }
        return true;
    }

    // ---- Combat pre-sync & EndTurnPhaseOne auto-reply ----

    private static void OnCombatStateSyncStarted()
    {
        MainThreadDispatcher.Post(() =>
        {
            VirtualTeammateManager.Instance.TryReplyCombatSyncForAllBots();
            VirtualTeammateManager.Instance.NotifyStateChanged("combat_state_sync_started");
        });
    }

    private static void OnPlayerReadyToBeginEnemyTurn(Player __0)
    {
        if (__0 != null && !VirtualTeammateManager.Instance.IsVirtualPeer(__0.NetId))
        {
            MainThreadDispatcher.Post(() =>
            {
                VirtualTeammateManager.Instance.TrySendReadyToBeginEnemyTurnForAllBots();
            });
        }
    }

    private static void OnActionQueueCombatStateChanged(ActionSynchronizerCombatState __0)
    {
        if (__0 == ActionSynchronizerCombatState.EndTurnPhaseOne)
        {
            // Fallback for cases where human allies are dead or end-turn phase one completes without human broadcast.
            Task.Delay(150).ContinueWith(_ =>
            {
                MainThreadDispatcher.Post(() =>
                {
                    VirtualTeammateManager.Instance.TrySendReadyToBeginEnemyTurnForAllBots();
                });
            });
        }
    }

    // ---- PlayerChoice capture hooks ----

    private static void OnReserveChoiceId(Player player, uint __result)
    {
        PlayerChoiceTracker.Instance.OnChoiceIdReserved(player, __result);
    }

    private static void OnReceivePlayerChoice(Player player, uint choiceId)
    {
        if (player != null)
            PlayerChoiceTracker.Instance.OnChoiceResolved(player.NetId, choiceId);
    }

    private static void OnActionPausedForChoice(GameAction action)
    {
        if (action?.Id is uint aid)
            PlayerChoiceTracker.Instance.RecordPausedAction(action.OwnerId, aid);
    }

    private static void OnActionResumedWithoutSync(uint id)
    {
        PlayerChoiceTracker.Instance.ClearPausedAction(id);
    }

    private static void PrefixCardSelectFromHand(
        PlayerChoiceContext context,
        Player player,
        CardSelectorPrefs prefs,
        Func<CardModel, bool>? filter)
    {
        if (player == null || !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
            return;

        var cards = player.PlayerCombatState?.Hand?.Cards;
        var filtered = cards != null && filter != null ? cards.Where(filter) : cards;
        PlayerChoiceTracker.Instance.RecordSelectionHint(
            player.NetId,
            context,
            "CardSelectCmd.FromHand",
            prefs.Prompt?.GetFormattedText(),
            prefs.MinSelect,
            prefs.MaxSelect,
            prefs.Cancelable,
            PlayerChoiceType.CombatCard,
            filtered);
    }

    private static void PrefixCardSelectFromHandForDiscard(
        PlayerChoiceContext context,
        Player player,
        CardSelectorPrefs prefs,
        Func<CardModel, bool>? filter)
    {
        if (player == null || !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
            return;

        var cards = player.PlayerCombatState?.Hand?.Cards;
        var filtered = cards != null && filter != null ? cards.Where(filter) : cards;
        PlayerChoiceTracker.Instance.RecordSelectionHint(
            player.NetId,
            context,
            "CardSelectCmd.FromHandForDiscard",
            prefs.Prompt?.GetFormattedText(),
            prefs.MinSelect,
            prefs.MaxSelect,
            prefs.Cancelable,
            PlayerChoiceType.CombatCard,
            filtered);
    }

    private static void PrefixCardSelectFromHandForUpgrade(
        PlayerChoiceContext context,
        Player player)
    {
        if (player == null || !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
            return;

        var cards = player.PlayerCombatState?.Hand?.Cards?.Where(c => c.IsUpgradable);
        PlayerChoiceTracker.Instance.RecordSelectionHint(
            player.NetId,
            context,
            "CardSelectCmd.FromHandForUpgrade",
            "Upgrade a card in hand",
            1,
            1,
            false,
            PlayerChoiceType.CombatCard,
            cards);
    }

    private static void PrefixCardSelectFromSimpleGrid(
        PlayerChoiceContext context,
        IReadOnlyList<CardModel> cardsIn,
        Player player,
        CardSelectorPrefs prefs)
    {
        if (player == null || !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
            return;

        PlayerChoiceTracker.Instance.RecordSelectionHint(
            player.NetId,
            context,
            "CardSelectCmd.FromSimpleGrid",
            prefs.Prompt?.GetFormattedText(),
            prefs.MinSelect,
            prefs.MaxSelect,
            prefs.Cancelable,
            PlayerChoiceType.Index,
            cardsIn);
    }

    private static void PrefixCardSelectFromSimpleGridForRewards(
        PlayerChoiceContext context,
        List<CardCreationResult> cards,
        Player player,
        CardSelectorPrefs prefs)
    {
        if (player == null || !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
            return;

        PlayerChoiceTracker.Instance.RecordSelectionHint(
            player.NetId,
            context,
            "CardSelectCmd.FromSimpleGridForRewards",
            prefs.Prompt?.GetFormattedText(),
            prefs.MinSelect,
            prefs.MaxSelect,
            prefs.Cancelable,
            PlayerChoiceType.Index,
            cards?.Select(r => r.Card));
    }

    private static void PrefixCardSelectFromCombatPile4(
        PlayerChoiceContext context,
        CardPile pile,
        Player player,
        CardSelectorPrefs prefs)
    {
        PrefixCardSelectFromCombatPile5(context, pile, player, prefs, null);
    }

    private static void PrefixCardSelectFromCombatPile5(
        PlayerChoiceContext context,
        CardPile pile,
        Player player,
        CardSelectorPrefs prefs,
        Func<CardModel, bool>? filter)
    {
        if (player == null || !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
            return;

        var cards = pile?.Cards;
        var filtered = cards != null && filter != null ? cards.Where(filter) : cards;
        string pileName = pile?.Type.ToString() ?? "CombatPile";
        PlayerChoiceTracker.Instance.RecordSelectionHint(
            player.NetId,
            context,
            $"CardSelectCmd.FromCombatPile({pileName})",
            prefs.Prompt?.GetFormattedText() ?? $"Select card from {pileName}",
            prefs.MinSelect,
            prefs.MaxSelect,
            prefs.Cancelable,
            PlayerChoiceType.CombatCard,
            filtered);
    }

    private static void PrefixCardRewardOnSelect(CardReward __instance)
    {
        var player = __instance?.Player;
        if (player == null || !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
            return;

        PlayerChoiceTracker.Instance.RecordSelectionHint(
            player.NetId,
            null,
            "CardReward.OnSelect",
            "Choose a card reward",
            __instance!.CanSkip ? 0 : 1,
            1,
            __instance.CanSkip,
            PlayerChoiceType.Index,
            __instance.Cards);
    }

    private static void PrefixCardSelectFromChooseACard(
        PlayerChoiceContext context,
        IReadOnlyList<CardModel> cards,
        Player player,
        bool canSkip)
    {
        if (player == null || !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
            return;

        PlayerChoiceTracker.Instance.RecordSelectionHint(
            player.NetId,
            context,
            "CardSelectCmd.FromChooseACardScreen",
            "Choose a card",
            canSkip ? 0 : 1,
            1,
            canSkip,
            PlayerChoiceType.Index,
            cards);
    }

    private static void PrefixCardSelectFromDeck(
        Player player,
        CardSelectorPrefs prefs)
    {
        if (player == null || !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
            return;

        PlayerChoiceTracker.Instance.RecordSelectionHint(
            player.NetId,
            null,
            "CardSelectCmd.FromDeck",
            prefs.Prompt?.GetFormattedText(),
            prefs.MinSelect,
            prefs.MaxSelect,
            prefs.Cancelable,
            PlayerChoiceType.DeckCard,
            player.Deck?.Cards);
    }

    private static void PrefixCardSelectFromDeckFiltered(
        Player player,
        CardSelectorPrefs prefs,
        Func<CardModel, bool>? filter)
    {
        if (player == null || !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
            return;

        var cards = player.Deck?.Cards;
        var filtered = cards != null && filter != null ? cards.Where(filter) : cards;
        PlayerChoiceTracker.Instance.RecordSelectionHint(
            player.NetId,
            null,
            "CardSelectCmd.FromDeck",
            prefs.Prompt?.GetFormattedText(),
            prefs.MinSelect,
            prefs.MaxSelect,
            prefs.Cancelable,
            PlayerChoiceType.DeckCard,
            filtered);
    }

    // ---- In-game UI & Main Menu startup hooks ----

    private static void OnGameReady()
    {
        MainThreadDispatcher.CaptureMainThread();
        VirtualTeammateManager.Instance.EnsureGameplayEventHooks();
        Callable.From(() =>
        {
            VirtualTeammateManager.Instance.EnsureGameplayEventHooks();
            InGameOverlayUi.Instance.EnsureMounted();
        }).CallDeferred();
    }

    private static void OnGameExitTree()
    {
        ModEntry.Shutdown();
    }

    private static bool PrefixGameInput(NGame __instance, InputEvent inputEvent)
    {
        if (inputEvent != null && InGameOverlayUi.Instance.HandleGlobalInput(inputEvent))
        {
            try { __instance.GetViewport()?.SetInputAsHandled(); } catch { }
            return false;
        }
        return true;
    }

    private static void OnMainMenuReady(NMainMenu __instance)
    {
        MainThreadDispatcher.CaptureMainThread();
        VirtualTeammateManager.Instance.EnsureGameplayEventHooks();
        InGameOverlayUi.Instance.EnsureMounted();
        MainMenuIntegration.OnMainMenuReady(__instance);
    }

    private static void OnMapVoteChanged()
    {
        bool autoVoted = VirtualTeammateManager.Instance.TryAutoVoteSinglePathForAllBots("human_map_vote");
        if (!autoVoted)
            VirtualTeammateManager.Instance.NotifyStateChanged("map_vote_changed");
    }

    private static void OnActChangePlayerReady(Player player)
    {
        if (player != null && !VirtualTeammateManager.Instance.IsVirtualPeer(player.NetId))
        {
            bool autoVoted = VirtualTeammateManager.Instance.TryAutoVoteNextActForAllBots("human_next_act_vote");
            if (!autoVoted)
                VirtualTeammateManager.Instance.NotifyStateChanged("act_change_vote");
            return;
        }
        VirtualTeammateManager.Instance.NotifyStateChanged("act_change_vote");
    }

    private static void OnSharedEventVoteChanged()
    {
        VirtualTeammateManager.Instance.NotifyStateChanged("shared_event_vote");
    }

    private static void OnTreasureVoteChanged()
    {
        VirtualTeammateManager.Instance.NotifyStateChanged("treasure_vote");
    }

    // ---- Steam Invite Dialog compatibility (unwrap VirtualPeerNetHost -> InnerHost temporarily) ----

    private static void PrefixTryOpenInviteDialog(INetGameService netService, out VirtualPeerNetHost? __state)
    {
        __state = null;
        if (netService is NetHostGameService hostSvc)
        {
            VirtualTeammateManager.Instance.TryUnwrapHostForInvite(hostSvc, out __state);
        }
    }

    private static void FinalizerTryOpenInviteDialog(INetGameService netService, VirtualPeerNetHost? __state)
    {
        if (__state != null && netService is NetHostGameService hostSvc)
        {
            VirtualTeammateManager.Instance.RestoreWrappedHostAfterInvite(hostSvc, __state);
        }
    }
}
