using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2McpTeammate;

public static class StateObserver
{
    private static readonly MethodInfo? GetRewardStateForPlayerMethod =
        typeof(RewardsSetSynchronizer).GetMethod("GetRewardStateForPlayer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    private static readonly FieldInfo? TreasureRoundField =
        typeof(TreasureRoomRelicSynchronizer).GetField("_currentRound", BindingFlags.Instance | BindingFlags.NonPublic);

    public static object BuildStatus()
    {
        var mgr = VirtualTeammateManager.Instance;
        var runMgr = RunManager.Instance;
        var runState = VirtualTeammateManager.GetCurrentRunState();

        string phase = "main_menu";
        if (runState != null && runMgr!.IsInProgress)
            phase = CombatManager.Instance?.IsInProgress == true ? "in_run_combat" : "in_run_room";
        else if (mgr.ActiveStartLobby != null)
            phase = "start_run_lobby";
        else if (mgr.ActiveLoadLobby != null)
            phase = "load_run_lobby";

        var loadedMods = GetLoadedModsList();
        var compatWarnings = GetCompatibilityWarnings(loadedMods);
        var serverSnap = ModEntry.Server?.GetConnectionSnapshot();

        return new
        {
            mod = ModEntry.ModId,
            version = ModEntry.ModVersion,
            phase,
            state_generation = mgr.StateGeneration,
            last_change_reason = mgr.LastChangeReason,
            primary_session = serverSnap?.PrimarySessionShortId,
            active_sessions = serverSnap?.ActiveSessions ?? 0,
            host_active = mgr.ActiveVirtualHost != null,
            host_net_id = mgr.ActiveVirtualHost?.NetId,
            net_game_type = runMgr?.NetService?.Type.ToString() ?? (mgr.ActiveHostService != null ? "Host" : "None"),
            available_characters = VirtualTeammateManager.GetAvailableCharacterIds(),
            loaded_mods_count = loadedMods.Count,
            other_gameplay_mods = loadedMods.Where(m => !m.IsSelf && m.AffectsGameplay).Select(m => $"{m.Name} ({m.Id} v{m.Version})").ToList(),
            compatibility_warnings = compatWarnings,
            virtual_teammates = mgr.GetBots().Select(b => new
            {
                peer_id = b.PeerId,
                name = b.Name,
                desired_character = b.DesiredCharacterId,
                desired_ready = b.DesiredReady,
                lobby_join_sent = b.LobbyJoinSent
            }).ToList(),
            start_lobby = mgr.ActiveStartLobby == null ? null : new
            {
                game_mode = mgr.ActiveStartLobby.GameMode.ToString(),
                ascension = mgr.ActiveStartLobby.Ascension,
                seed = mgr.ActiveStartLobby.Seed,
                players = mgr.ActiveStartLobby.Players.Select(p => new
                {
                    peer_id = p.id,
                    slot_id = p.slotId,
                    name = SafePlayerName(mgr.ActiveStartLobby.NetService.Platform, p.id),
                    character = p.character?.Id.Entry,
                    is_ready = p.isReady,
                    is_virtual = mgr.IsVirtualPeer(p.id)
                }).ToList()
            },
            load_lobby = mgr.ActiveLoadLobby == null ? null : new
            {
                game_mode = mgr.ActiveLoadLobby.GameMode.ToString(),
                save_player_ids = mgr.ActiveLoadLobby.Run.Players.Select(p => p.NetId).ToList(),
                connected_players = mgr.ActiveLoadLobby.Players.Select(p => new
                {
                    peer_id = p.id,
                    name = SafePlayerName(mgr.ActiveLoadLobby.NetService.Platform, p.id),
                    is_ready = p.isReady,
                    is_virtual = mgr.IsVirtualPeer(p.id)
                }).ToList()
            },
            pending_choices = PlayerChoiceTracker.Instance.GetAllPending().Select(SerializePendingChoice).ToList(),
            chat = TeammateChatHub.Instance.BuildChatSummaryForMcp(markUnreadRead: false)
        };
    }

    public static object BuildObservation(ulong? requestedPeerId, bool includeDeck, bool verbose = false)
    {
        var mgr = VirtualTeammateManager.Instance;
        var runMgr = RunManager.Instance;
        var runState = VirtualTeammateManager.GetCurrentRunState();

        if (runState == null || !runMgr!.IsInProgress)
        {
            return new
            {
                in_run = false,
                status = BuildStatus()
            };
        }

        ulong peerId = requestedPeerId ?? (mgr.GetBots().FirstOrDefault()?.PeerId ?? runMgr.NetService.NetId);
        var botPlayer = runState.GetPlayer(peerId);
        var currentRoom = runState.CurrentRoom;
        var combatRoom = currentRoom as CombatRoom;
        var combatState = combatRoom?.CombatState;
        bool inCombat = CombatManager.Instance?.IsInProgress == true && combatState != null;

        return new
        {
            in_run = true,
            compact = !verbose,
            state_generation = mgr.StateGeneration,
            last_change_reason = mgr.LastChangeReason,
            perspective_peer_id = peerId,
            is_virtual_teammate = mgr.IsVirtualPeer(peerId),
            run = new
            {
                act_index = runState.CurrentActIndex,
                act_floor = runState.ActFloor,
                total_floor = runState.TotalFloor,
                ascension = runState.AscensionLevel,
                game_mode = runState.GameMode.ToString(),
                room_type = currentRoom?.RoomType.ToString() ?? "None",
                room_model_id = currentRoom?.ModelId?.ToString(),
                current_map_coord = runState.CurrentMapCoord is MapCoord mc ? new { col = mc.col, row = mc.row } : null,
                is_game_over = runState.IsGameOver
            },
            players = runState.Players.Select(p => SerializePlayerSummary(p, runMgr.NetService.Platform, inCombat, verbose)).ToList(),
            teammate = botPlayer == null ? null : SerializeTeammateDetail(botPlayer, inCombat, includeDeck),
            combat = inCombat ? SerializeCombat(combatState!, botPlayer, runState, verbose) : null,
            map = SerializeMapState(runState, runMgr.MapSelectionSynchronizer, peerId),
            event_room = currentRoom is EventRoom ? SerializeEventState(runMgr.EventSynchronizer, botPlayer, runState, runMgr.NetService.Platform) : null,
            rest_site = currentRoom is RestSiteRoom ? SerializeRestSiteState(runMgr.RestSiteSynchronizer, botPlayer) : null,
            shop = currentRoom is MerchantRoom ? SerializeShopState(runMgr.MerchantSynchronizer, botPlayer) : null,
            rewards = inCombat ? null : SerializeRewardsState(runMgr.RewardsSetSynchronizer, botPlayer),
            treasure_relics = SerializeTreasureState(runMgr.TreasureRoomRelicSynchronizer, runState),
            pending_choices = PlayerChoiceTracker.Instance.GetPendingForPeer(peerId).Select(SerializePendingChoice).ToList(),
            chat = TeammateChatHub.Instance.BuildChatSummaryForMcp(markUnreadRead: false, includeRecent: verbose),
            extension_state = McpExtensionRegistry.CollectExtraState(peerId)
        };
    }

    private static object SerializePlayerSummary(Player p, PlatformType platform, bool inCombat, bool verbose)
    {
        var pcs = p.PlayerCombatState;
        return new
        {
            peer_id = p.NetId,
            name = SafePlayerName(platform, p.NetId),
            is_virtual = VirtualTeammateManager.Instance.IsVirtualPeer(p.NetId),
            character = p.Character?.Id.Entry,
            hp = p.Creature.CurrentHp,
            max_hp = p.Creature.MaxHp,
            block = p.Creature.Block,
            is_alive = p.Creature.IsAlive,
            gold = p.Gold,
            energy = pcs?.Energy,
            max_energy = pcs?.MaxEnergy ?? p.MaxEnergy,
            stars = pcs?.Stars,
            hand_count = pcs?.Hand?.Cards.Count,
            ended_turn = inCombat && CombatManager.Instance?.IsPlayerReadyToEndTurn(p) == true,
            powers = p.Creature.Powers.Select(pow => SerializePower(pow, verbose)).ToList(),
            relics = p.Relics.Select(r => new
            {
                id = r.Id.Entry,
                title = r.Title?.GetFormattedText(),
                counter = r.ShowCounter ? (int?)r.DisplayAmount : null,
                description = verbose ? SafeLoc(() => r.DynamicDescription) : null
            }).ToList(),
            potions = p.PotionSlots
                .Select((pot, idx) => (pot, idx))
                .Where(x => verbose || x.pot != null)
                .Select(x => new
                {
                    slot = x.idx,
                    id = x.pot?.Id.Entry,
                    title = x.pot?.Title?.GetFormattedText(),
                    target_type = x.pot?.TargetType.ToString(),
                    usage = x.pot?.Usage.ToString(),
                    description = verbose && x.pot != null ? SafeLoc(() => x.pot.DynamicDescription) : null
                }).ToList()
        };
    }

    private static object SerializeTeammateDetail(Player p, bool inCombat, bool includeDeck)
    {
        var pcs = p.PlayerCombatState;
        return new
        {
            peer_id = p.NetId,
            character = p.Character?.Id.Entry,
            hp = p.Creature.CurrentHp,
            max_hp = p.Creature.MaxHp,
            block = p.Creature.Block,
            gold = p.Gold,
            energy = pcs?.Energy,
            max_energy = pcs?.MaxEnergy ?? p.MaxEnergy,
            stars = pcs?.Stars,
            turn_number = pcs?.TurnNumber,
            ended_turn = inCombat && CombatManager.Instance?.IsPlayerReadyToEndTurn(p) == true,
            hand = pcs == null ? null : pcs.Hand.Cards.Select((c, i) => SerializeCard(c, i, inHand: true)).ToList(),
            draw_pile_count = pcs?.DrawPile?.Cards.Count,
            draw_pile = inCombat && pcs?.DrawPile?.Cards != null ? FormatCompactPile(pcs.DrawPile.Cards, sortById: true) : null,
            discard_pile_count = pcs?.DiscardPile?.Cards.Count,
            discard_pile = inCombat && pcs?.DiscardPile?.Cards != null ? FormatCompactPile(pcs.DiscardPile.Cards, sortById: false) : null,
            exhaust_pile_count = pcs?.ExhaustPile?.Cards.Count,
            deck_count = p.Deck.Cards.Count,
            deck = includeDeck ? p.Deck.Cards.Select((c, i) => SerializeCard(c, i, inHand: false)).ToList() : null
        };
    }

    private static List<string> FormatCompactPile(IEnumerable<CardModel> cards, bool sortById)
    {
        var items = new List<(uint id, string label)>();
        foreach (var c in cards)
        {
            if (c == null) continue;
            uint cid = NetCombatCardDb.Instance.TryGetCardId(c, out uint found) ? found : 0;
            string title = string.IsNullOrEmpty(c.Title) ? c.Id.Entry : c.Title;
            string label = cid > 0 ? $"{cid}:{title}" : title;
            items.Add((cid, label));
        }
        if (sortById)
            items.Sort((a, b) => a.id.CompareTo(b.id));
        return items.Select(x => x.label).ToList();
    }

    private static object SerializeCard(CardModel c, int index, bool inHand)
    {
        uint? combatCardId = null;
        if (NetCombatCardDb.Instance.TryGetCardId(c, out uint cid))
            combatCardId = cid;

        int? energyCost = null;
        try { energyCost = c.EnergyCost?.GetResolved(); } catch { }

        bool canPlay = false;
        string? unplayableReason = null;
        if (inHand)
        {
            try
            {
                UnplayableReason reason = default;
                AbstractModel? preventer = null;
                canPlay = c.CanPlay(out reason, out preventer);
                if (!canPlay) unplayableReason = reason.ToString();
            }
            catch { }
        }

        string desc = "";
        try { desc = c.GetDescriptionForPile(inHand ? PileType.Hand : PileType.Deck, null) ?? ""; } catch { }

        List<string>? keywords = null;
        try
        {
            var kws = c.Keywords?.Select(k => k.ToString()).ToList();
            if (kws != null && kws.Count > 0) keywords = kws;
        }
        catch { }

        List<string>? tags = null;
        try
        {
            var tgs = c.Tags?.Select(t => t.ToString()).ToList();
            if (tgs != null && tgs.Count > 0) tags = tgs;
        }
        catch { }

        return new
        {
            index,
            combat_card_id = combatCardId,
            model_id = c.Id.ToString(),
            entry = c.Id.Entry,
            title = c.Title,
            type = c.Type.ToString(),
            cost = c.EnergyCost?.CostsX == true ? "X" : energyCost?.ToString(),
            star_cost = c.CurrentStarCost > 0 ? (int?)c.CurrentStarCost : null,
            target_type = c.TargetType.ToString(),
            upgraded = c.CurrentUpgradeLevel,
            can_play = canPlay,
            unplayable_reason = unplayableReason,
            keywords,
            tags,
            description = desc
        };
    }

    private static object SerializeCombat(CombatState combat, Player? perspectivePlayer, RunState runState, bool verbose)
    {
        var allies = combat.Allies;
        int totalIncomingDamage = 0;
        int attackingEnemyCount = 0;

        var enemyEntries = new List<object>();
        foreach (var e in combat.Enemies)
        {
            var (intents, enemyTotalDmg) = SerializeIntentsWithDamage(e, allies);
            if (e.IsAlive && enemyTotalDmg > 0)
            {
                totalIncomingDamage += enemyTotalDmg;
                attackingEnemyCount++;
            }

            enemyEntries.Add(new
            {
                combat_id = e.CombatId,
                model_id = e.ModelId?.Entry,
                name = e.Name,
                hp = e.CurrentHp,
                max_hp = e.MaxHp,
                block = e.Block,
                is_alive = e.IsAlive,
                is_hittable = e.IsHittable,
                total_attack_damage = enemyTotalDmg > 0 ? (int?)enemyTotalDmg : null,
                powers = e.Powers.Select(pow => SerializePower(pow, verbose)).ToList(),
                intents
            });
        }

        return new
        {
            round = combat.RoundNumber,
            side = combat.CurrentSide.ToString(),
            encounter = combat.Encounter?.Id.Entry,
            player_actions_disabled = CombatManager.Instance?.PlayerActionsDisabled ?? false,
            tactical_summary = BuildTacticalSummary(perspectivePlayer, runState, totalIncomingDamage, attackingEnemyCount),
            enemies = enemyEntries
        };
    }

    private static object BuildTacticalSummary(Player? botPlayer, RunState runState, int totalIncomingDamage, int attackingEnemyCount)
    {
        int hp = botPlayer?.Creature.CurrentHp ?? 0;
        int maxHp = Math.Max(1, botPlayer?.Creature.MaxHp ?? 1);
        int hpPct = (int)Math.Round(100.0 * hp / maxHp);
        int block = botPlayer?.Creature.Block ?? 0;
        int unblockedGap = Math.Max(0, totalIncomingDamage - block);
        bool lethalRisk = botPlayer != null && totalIncomingDamage > 0 && unblockedGap >= hp;
        bool lowHpWarning = botPlayer != null && hpPct <= 35;

        int playableCards = 0;
        var pcs = botPlayer?.PlayerCombatState;
        if (pcs?.Hand?.Cards != null)
        {
            foreach (var card in pcs.Hand.Cards)
            {
                try
                {
                    if (card.CanPlay(out _, out _))
                        playableCards++;
                }
                catch { }
            }
        }

        int humanCount = 0;
        int humanEndedCount = 0;
        foreach (var p in runState.Players)
        {
            if (VirtualTeammateManager.Instance.IsVirtualPeer(p.NetId))
                continue;
            humanCount++;
            if (CombatManager.Instance?.IsPlayerReadyToEndTurn(p) == true)
                humanEndedCount++;
        }

        var directives = new List<string>();
        if (lethalRisk)
            directives.Add($"LETHAL_RISK: Incoming {totalIncomingDamage} vs Block {block} + HP {hp}. Prioritize lethal kill, Weak, or full mitigation immediately.");
        else if (unblockedGap >= 15)
            directives.Add($"HIGH_UNBLOCKED_DAMAGE: {unblockedGap} unblocked damage incoming (Total {totalIncomingDamage}, Block {block}). Check defense before greed attacking.");
        if (lowHpWarning)
            directives.Add($"LOW_HP: Teammate at {hp}/{maxHp} ({hpPct}%). Prioritize survival and HP preservation.");
        if (humanCount > 0 && humanEndedCount == humanCount)
            directives.Add("HUMANS_ENDED_TURN: All human teammate(s) have already ended their turn; finish your turn promptly.");

        return new
        {
            total_incoming_damage = totalIncomingDamage,
            attacking_enemy_count = attackingEnemyCount,
            teammate_hp = hp,
            teammate_max_hp = maxHp,
            teammate_hp_pct = hpPct,
            teammate_block = block,
            unblocked_damage_gap = unblockedGap,
            lethal_risk = lethalRisk,
            low_hp_warning = lowHpWarning,
            energy_remaining = pcs?.Energy ?? 0,
            playable_card_count = playableCards,
            human_allies_count = humanCount,
            human_allies_ended_turn = humanEndedCount,
            all_human_allies_ended_turn = humanCount > 0 && humanEndedCount == humanCount,
            directives
        };
    }

    private static (List<object> intents, int totalDamage) SerializeIntentsWithDamage(Creature enemy, IReadOnlyList<Creature> allies)
    {
        var result = new List<object>();
        int totalDmg = 0;
        var move = enemy.Monster?.NextMove;
        if (move == null || move.Intents == null)
            return (result, 0);

        foreach (var intent in move.Intents)
        {
            string? label = null;
            try { label = intent.GetIntentLabel(allies, enemy)?.GetFormattedText(); } catch { }

            int? singleDmg = null;
            int? repeats = null;
            int? intentTotal = null;

            if (intent is AttackIntent ai)
            {
                try
                {
                    singleDmg = ai.GetSingleDamage(allies, enemy);
                    repeats = ai.Repeats;
                    intentTotal = ai.GetTotalDamage(allies, enemy);
                    if (intentTotal > 0) totalDmg += intentTotal.Value;
                }
                catch { }
            }

            result.Add(new
            {
                type = intent.IntentType.ToString(),
                label,
                single_damage = singleDmg,
                repeats,
                total_damage = intentTotal
            });
        }
        return (result, totalDmg);
    }

    private static object SerializePower(PowerModel pow, bool verbose)
    {
        string? desc = null;
        if (verbose)
        {
            try
            {
                foreach (var tip in pow.HoverTips)
                {
                    if (tip is HoverTip ht && !string.IsNullOrWhiteSpace(ht.Description))
                    {
                        desc = ht.Description;
                        break;
                    }
                }
            }
            catch { }

            if (string.IsNullOrWhiteSpace(desc))
            {
                try
                {
                    if (pow.GetDumbHoverTip() is HoverTip dht && !string.IsNullOrWhiteSpace(dht.Description))
                        desc = dht.Description;
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(desc))
                desc = SafeLoc(() => pow.Description);
        }

        return new
        {
            id = pow.Id.Entry,
            title = pow.Title?.GetFormattedText(),
            amount = pow.DisplayAmount,
            type = pow.Type.ToString(),
            description = desc
        };
    }

    private static object? SerializeMapState(RunState runState, MapSelectionSynchronizer? mapSync, ulong perspectivePeerId)
    {
        if (runState.Map == null) return null;

        var nextCoords = new List<object>();
        var cur = runState.CurrentMapPoint;
        if (cur != null)
        {
            foreach (var child in cur.Children)
            {
                nextCoords.Add(new
                {
                    col = child.coord.col,
                    row = child.coord.row,
                    type = child.PointType.ToString()
                });
            }
        }
        else if (runState.Map.startMapPoints != null)
        {
            foreach (var pt in runState.Map.startMapPoints)
            {
                nextCoords.Add(new
                {
                    col = pt.coord.col,
                    row = pt.coord.row,
                    type = pt.PointType.ToString()
                });
            }
        }

        var votes = new List<object>();
        if (mapSync != null)
        {
            foreach (var p in runState.Players)
            {
                var v = mapSync.GetVote(p);
                votes.Add(new
                {
                    peer_id = p.NetId,
                    vote = v.HasValue ? new { col = v.Value.coord.col, row = v.Value.coord.row } : null
                });
            }
        }

        bool canVoteNextAct = VirtualTeammateManager.CanVoteNextActNow(runState);
        var nextActReadyPeers = canVoteNextAct ? VirtualTeammateManager.GetNextActReadyPeers(runState) : null;
        string? nextActHint = null;
        if (canVoteNextAct && nextActReadyPeers != null && !nextActReadyPeers.Contains(perspectivePeerId))
        {
            nextActHint = "BOSS_CLEARED: Call sts2_map_vote(next_act=true) once rewards are done to advance to the next Act.";
        }

        return new
        {
            next_nodes = nextCoords,
            single_path = nextCoords.Count == 1 ? (bool?)true : null,
            votes,
            can_vote_next_act = canVoteNextAct ? (bool?)true : null,
            next_act_ready_peers = nextActReadyPeers is { Count: > 0 } ? nextActReadyPeers : null,
            action_hint = nextActHint
        };
    }

    private static object? SerializeEventState(EventSynchronizer? evSync, Player? botPlayer, RunState runState, PlatformType platform)
    {
        if (evSync == null || botPlayer == null) return null;
        var ev = evSync.GetEventForPlayer(botPlayer);
        if (ev == null) return null;

        string? desc = SafeEventLoc(ev, ev.Description);
        if (string.IsNullOrWhiteSpace(desc) || desc.Contains(".pages.", StringComparison.Ordinal))
        {
            string? initDesc = SafeEventLoc(ev, ev.InitialDescription);
            if (!string.IsNullOrWhiteSpace(initDesc) && !initDesc.Contains(".pages.", StringComparison.Ordinal))
                desc = initDesc;
        }

        List<object>? sharedVotes = null;
        if (evSync.IsShared)
        {
            sharedVotes = new List<object>();
            foreach (var p in runState.Players)
            {
                uint? v = null;
                try { v = evSync.GetPlayerVote(p); } catch { }
                sharedVotes.Add(new
                {
                    peer_id = p.NetId,
                    name = SafePlayerName(platform, p.NetId),
                    is_virtual = VirtualTeammateManager.Instance.IsVirtualPeer(p.NetId),
                    voted_option_index = v.HasValue ? (int?)v.Value : null
                });
            }
        }

        return new
        {
            id = ev.Id.Entry,
            title = SafeEventLoc(ev, ev.Title),
            description = desc,
            is_shared = evSync.IsShared,
            is_finished = ev.IsFinished,
            votes = sharedVotes,
            options = ev.CurrentOptions.Select((opt, idx) =>
            {
                bool willKill = false;
                try { willKill = opt.WillKillPlayer?.Invoke(botPlayer) == true; } catch { }
                return new
                {
                    index = idx,
                    text_key = opt.TextKey,
                    title = SafeEventLoc(ev, opt.Title, opt.Relic),
                    description = SafeEventLoc(ev, opt.Description, opt.Relic),
                    relic = opt.Relic?.Id.Entry,
                    is_locked = opt.IsLocked,
                    is_proceed = opt.IsProceed,
                    will_kill_player = willKill ? (bool?)true : null
                };
            }).ToList()
        };
    }

    private static string? SafeEventLoc(EventModel ev, LocString? loc, RelicModel? optRelic = null)
    {
        if (loc == null) return null;
        try
        {
            var copy = new LocString(loc.LocTable, loc.LocEntryKey);
            ev.DynamicVars?.AddTo(copy);
            copy.AddVariablesFrom(loc);
            if (optRelic != null)
            {
                try { copy.Add("Relic", optRelic.Title); } catch { }
            }
            string? formatted = copy.GetFormattedText();
            if (!string.IsNullOrWhiteSpace(formatted))
                return formatted;
        }
        catch { }

        try
        {
            string? raw = loc.GetRawText();
            if (!string.IsNullOrWhiteSpace(raw))
                return raw;
        }
        catch { }

        return SafeLoc(() => loc);
    }

    private static object? SerializeRestSiteState(RestSiteSynchronizer? restSync, Player? botPlayer)
    {
        if (restSync == null || botPlayer == null) return null;
        var options = restSync.GetOptionsForPlayer(botPlayer);
        return new
        {
            chosen_index = restSync.GetChosenOptionIndex(botPlayer.NetId),
            options = options?.Select((o, idx) => new
            {
                index = idx,
                id = o.OptionId,
                title = SafeLoc(() => o.Title),
                description = SafeLoc(() => o.Description),
                enabled = o.IsEnabled
            }).ToList()
        };
    }

    private static object? SerializeShopState(MerchantSynchronizer? shopSync, Player? botPlayer)
    {
        if (shopSync == null || botPlayer == null) return null;
        var inv = shopSync.GetInventoryFor(botPlayer);
        if (inv == null) return null;

        return new
        {
            gold = botPlayer.Gold,
            entries = inv.AllEntries.Select(e => new
            {
                id = e.Id,
                kind = e.GetType().Name,
                title = DescribeMerchantEntry(e),
                cost = e.Cost,
                stocked = e.IsStocked,
                affordable = e.EnoughGold
            }).ToList()
        };
    }

    private static string DescribeMerchantEntry(MerchantEntry entry) => entry switch
    {
        MerchantCardEntry c => $"{c.CreationResult?.Card?.Title} ({c.CreationResult?.Card?.Id.Entry})",
        MerchantRelicEntry r => $"{r.Model?.Title?.GetFormattedText()} ({r.Model?.Id.Entry})",
        MerchantPotionEntry p => $"{p.Model?.Title?.GetFormattedText()} ({p.Model?.Id.Entry})",
        MerchantCardRemovalEntry => "Card Removal Service",
        _ => DescribeUnknownObject(entry)
    };

    private static object? SerializeRewardsState(RewardsSetSynchronizer? rewardSync, Player? botPlayer)
    {
        if (rewardSync == null || botPlayer == null || GetRewardStateForPlayerMethod == null) return null;
        try
        {
            var state = GetRewardStateForPlayerMethod.Invoke(rewardSync, new object[] { botPlayer });
            if (state == null) return null;

            var stackField = state.GetType().GetField("rewardsStack", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (stackField?.GetValue(state) is not System.Collections.IEnumerable stack) return null;

            var sets = new List<object>();
            foreach (var item in stack)
            {
                var setField = item.GetType().GetField("set", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (setField?.GetValue(item) is not RewardsSet rs) continue;

                sets.Add(new
                {
                    set_id = rs.Id,
                    disallow_skipping = rs.DisallowSkipping,
                    rewards = rs.Rewards.Select((r, idx) => new
                    {
                        index = idx,
                        kind = r.GetType().Name,
                        description = r.Description?.GetFormattedText() ?? DescribeUnknownObject(r),
                        selected = r.SuccessfullySelected,
                        cards = r is CardReward cr ? cr.Cards.Select(c => new
                        {
                            id = c.Id.Entry,
                            title = c.Title,
                            type = c.Type.ToString(),
                            cost = c.EnergyCost?.CostsX == true ? "X" : SafeCardCost(c),
                            description = SafeCardDesc(c)
                        }).ToList() : null,
                        gold = r is GoldReward gr ? (int?)gr.Amount : null,
                        relic = r is RelicReward rr ? rr.Relic?.Id.Entry : null,
                        relic_description = r is RelicReward rr2 ? SafeLoc(() => rr2.Relic?.DynamicDescription) : null,
                        potion = r is PotionReward pr ? pr.Potion?.Id.Entry : null,
                        potion_description = r is PotionReward pr2 ? SafeLoc(() => pr2.Potion?.DynamicDescription) : null
                    }).ToList()
                });
            }

            return sets.Count > 0 ? sets : null;
        }
        catch
        {
            return null;
        }
    }

    private static object? SerializeTreasureState(TreasureRoomRelicSynchronizer? trSync, RunState runState)
    {
        if (trSync == null || trSync.CurrentRelics == null || trSync.CurrentRelics.Count == 0)
            return null;

        int round = TreasureRoundField != null ? (int)(TreasureRoundField.GetValue(trSync) ?? 0) : 0;
        return new
        {
            round,
            relics = trSync.CurrentRelics.Select((r, idx) => new
            {
                index = idx,
                id = r.Id.Entry,
                title = SafeLoc(() => r.Title),
                description = SafeLoc(() => r.DynamicDescription)
            }).ToList()
        };
    }

    public sealed record RewardEntrySnapshot(
        int Index,
        string Kind,
        bool IsCardReward,
        bool IsPotionReward,
        bool Selected,
        string Description);

    public sealed record RewardSetSnapshot(
        int SetId,
        bool DisallowSkipping,
        bool HasEmptyPotionSlot,
        List<RewardEntrySnapshot> Entries);

    public static RewardSetSnapshot? InspectRewardSet(ulong peerId, int? requestedSetId)
    {
        var runMgr = RunManager.Instance;
        var runState = VirtualTeammateManager.GetCurrentRunState();
        var rewardSync = runMgr?.RewardsSetSynchronizer;
        var botPlayer = runState?.GetPlayer(peerId);
        if (rewardSync == null || botPlayer == null || GetRewardStateForPlayerMethod == null)
            return null;

        try
        {
            var state = GetRewardStateForPlayerMethod.Invoke(rewardSync, new object[] { botPlayer });
            if (state == null) return null;

            var stackField = state.GetType().GetField("rewardsStack", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (stackField?.GetValue(state) is not System.Collections.IEnumerable stack) return null;

            bool hasEmptyPotionSlot = botPlayer.PotionSlots.Any(p => p == null);
            RewardSetSnapshot? fallback = null;

            foreach (var item in stack)
            {
                var setField = item.GetType().GetField("set", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (setField?.GetValue(item) is not RewardsSet rs) continue;

                var snap = new RewardSetSnapshot(
                    rs.Id,
                    rs.DisallowSkipping,
                    hasEmptyPotionSlot,
                    rs.Rewards.Select((r, idx) => new RewardEntrySnapshot(
                        idx,
                        r.GetType().Name,
                        r is CardReward,
                        r is PotionReward,
                        r.SuccessfullySelected,
                        r.Description?.GetFormattedText() ?? DescribeUnknownObject(r))).ToList());

                if (requestedSetId.HasValue && rs.Id == requestedSetId.Value)
                    return snap;

                fallback ??= snap;
            }

            return requestedSetId.HasValue ? null : fallback;
        }
        catch
        {
            return null;
        }
    }

    internal static object SerializePendingChoice(PendingBotChoice c) => new
    {
        peer_id = c.PeerId,
        choice_id = c.ChoiceId,
        action_id = c.ActionId,
        source = c.Source,
        prompt = c.Prompt,
        min_select = c.MinSelect,
        max_select = c.MaxSelect,
        cancelable = c.Cancelable,
        suggested_type = c.SuggestedType.ToString(),
        candidates = c.CandidateCards.Select(card => new
        {
            index = card.Index,
            combat_card_id = card.CombatCardId,
            model_id = card.ModelId,
            title = card.Title,
            upgrade_level = card.UpgradeLevel,
            pile = card.Pile,
            description = card.Description
        }).ToList()
    };

    private static string SafePlayerName(PlatformType platform, ulong id)
    {
        if (VirtualTeammateManager.Instance.TryGetBotName(id, out var botName))
            return botName;
        try { return PlatformUtil.GetPlayerName(platform, id); }
        catch { return id.ToString(); }
    }

    private sealed record LoadedModInfo(
        string Id,
        string Name,
        string Version,
        string Author,
        string Description,
        bool AffectsGameplay,
        string Source,
        string State,
        bool IsSelf);

    private static List<LoadedModInfo> GetLoadedModsList()
    {
        var list = new List<LoadedModInfo>();
        try
        {
            var mods = ModManager.GetLoadedMods();
            if (mods == null) return list;
            foreach (var m in mods)
            {
                var man = m.manifest;
                string id = man?.id ?? "unknown";
                list.Add(new LoadedModInfo(
                    id,
                    man?.name ?? id,
                    man?.version ?? m.version?.ToString() ?? "unknown",
                    man?.author ?? "",
                    man?.description ?? "",
                    man?.affectsGameplay ?? false,
                    m.modSource.ToString(),
                    m.state.ToString(),
                    string.Equals(id, ModEntry.ModId, StringComparison.OrdinalIgnoreCase)));
            }
        }
        catch { }
        return list;
    }

    public static List<string> GetCompatibilityWarnings() => GetCompatibilityWarnings(GetLoadedModsList());

    private static List<string> GetCompatibilityWarnings(List<LoadedModInfo> mods)
    {
        var warnings = new List<string>();
        foreach (var m in mods)
        {
            if (string.Equals(m.Id, "MpLib", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(
                    $"检测到不兼容联机同步 Mod「{m.Name} v{m.Version}」：MpLib 会跳过非本机虚拟队友的涅奥事件本地回放（skipped-replay），导致离开涅奥房间时死锁在 AwaitPendingOptionTasks。建议在模组管理中暂时禁用 MpLib 后重启游戏。");
            }
        }
        return warnings;
    }

    public static object BuildLoadedModsReport()
    {
        var mods = GetLoadedModsList();
        return new
        {
            is_running_modded = SafeIsRunningModded(),
            total_loaded = mods.Count,
            other_gameplay_mod_count = mods.Count(m => !m.IsSelf && m.AffectsGameplay),
            compatibility_warnings = GetCompatibilityWarnings(mods),
            mods = mods.Select(m => new
            {
                id = m.Id,
                name = m.Name,
                version = m.Version,
                author = m.Author,
                description = m.Description,
                affects_gameplay = m.AffectsGameplay,
                source = m.Source,
                state = m.State,
                is_self = m.IsSelf
            }).ToList(),
            extensions = McpExtensionRegistry.GetSummary(),
            compatibility_note = "Cards, relics, potions, powers, characters, enemies, events, and standard shop/reward models added by third-party mods are observed generically via titles, dynamic descriptions, keywords, and exact AttackIntent damage. Only custom third-party popups or non-standard UI buttons require an extension bridge or asking the human player via sts2_chat_send."
        };
    }

    private static bool SafeIsRunningModded()
    {
        try { return ModManager.IsRunningModded(); }
        catch { return true; }
    }

    private static string? SafeLoc(Func<LocString?> getter)
    {
        try
        {
            var loc = getter();
            string? text = loc?.GetFormattedText();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch { return null; }
    }

    private static string? SafeCardCost(CardModel c)
    {
        try { return c.EnergyCost?.GetResolved().ToString(); }
        catch { return null; }
    }

    private static string? SafeCardDesc(CardModel c)
    {
        try
        {
            string? s = c.GetDescriptionForPile(PileType.Deck, null);
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
        catch { return null; }
    }

    private static string DescribeUnknownObject(object? obj)
    {
        if (obj == null) return "Unknown";
        var t = obj.GetType();
        var parts = new List<string>();

        foreach (string propName in new[] { "Title", "Name", "DynamicDescription", "Description" })
        {
            try
            {
                var p = t.GetProperty(propName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (p == null) continue;
                object? val = p.GetValue(obj);
                string? text = val switch
                {
                    LocString ls => ls.GetFormattedText(),
                    string s => s,
                    _ => null
                };
                if (!string.IsNullOrWhiteSpace(text))
                    parts.Add(text.Trim());
            }
            catch { }
        }

        return parts.Count > 0 ? $"{t.Name}: {string.Join(" - ", parts.Distinct())}" : t.Name;
    }
}
