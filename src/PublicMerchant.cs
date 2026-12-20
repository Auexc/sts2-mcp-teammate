#if STS2_PUBLIC
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2McpTeammate;

internal static class PublicMerchant
{
    private sealed record Buyer(VirtualPeerNetHost Host, Player Player, RunLocation Location);
    private static readonly AsyncLocal<Buyer?> Current = new();
    // Accessed only on the game thread. Keep a second tool call from buying the same slot mid-animation.
    private static readonly HashSet<Player> Pending = new();
    private static readonly Func<OneOffSynchronizer, Player, int, bool, Task<bool>> RemoveCard =
        AccessTools.MethodDelegate<Func<OneOffSynchronizer, Player, int, bool, Task<bool>>>(
            AccessTools.Method(typeof(OneOffSynchronizer), "DoMerchantCardRemoval"));

    internal static void Apply(Harmony harmony)
    {
        // v0.111.1 purchases use the native entry logic but identify the sender as the local player.
        // During a bot purchase, relay only its four shop notifications with its own peer ID.
        foreach (string name in new[] { "SyncLocalGoldLost", "SyncLocalObtainedCard", "SyncLocalObtainedRelic", "SyncLocalObtainedPotion" })
            harmony.Patch(AccessTools.Method(typeof(RewardSynchronizer), name),
                prefix: new HarmonyMethod(typeof(PublicMerchant), name));
    }

    internal static void Purchase(VirtualPeerNetHost host, RunState run, ulong peerId, uint id)
    {
        Player player = run.GetPlayer(peerId) ?? throw new InvalidOperationException("Buyer is not in this run.");
        var inventory = (run.CurrentRoom as MerchantRoom)?.Inventories.FirstOrDefault(i => i.Player == player)
            ?? throw new InvalidOperationException("No merchant inventory for this teammate.");
        var entry = id <= int.MaxValue ? inventory.AllEntries.ElementAtOrDefault((int)id) : null;
        if (entry == null || !entry.IsStocked || !entry.EnoughGold)
            throw new InvalidOperationException("Shop entry is unavailable or unaffordable. Refresh sts2_observe.");
        if (!Pending.Add(player))
            throw new InvalidOperationException("A purchase is already pending for this teammate.");
        _ = FinishPurchase(new Buyer(host, player, run.RunLocation), inventory, entry);
    }

    private static async Task FinishPurchase(Buyer buyer, MerchantInventory inventory, MerchantEntry entry)
    {
        Current.Value = buyer;
        try
        {
            bool bought;
            if (entry is MerchantCardRemovalEntry removal)
            {
                // The local wrapper opens the host's deck and updates the host's shop widget.
                // Use the same per-player removal as the game's remote removal handler.
                int cost = removal.Cost;
                buyer.Host.RelayShopMessage(buyer.Player.NetId, new MerchantCardRemovalMessage { Location = buyer.Location, goldCost = cost });
                bought = await RemoveCard(RunManager.Instance.OneOffSynchronizer, buyer.Player, cost, true);
                if (bought)
                {
                    removal.SetUsed();
                    await Hook.AfterItemPurchased(buyer.Player.RunState, buyer.Player, removal, cost);
                    removal.InvokePurchaseCompleted(removal);
                }
            }
            else
                bought = await entry.OnTryPurchaseWrapper(inventory);

            if (!bought) TeammateChatHub.Instance.AddSystemLog("商店购买未完成，请检查队友库存或选牌结果。");
        }
        catch (Exception ex)
        {
            TeammateChatHub.Instance.AddSystemLog($"商店购买失败：{ex.Message}");
        }
        finally
        {
            Current.Value = null;
            Pending.Remove(buyer.Player);
            VirtualTeammateManager.Instance.NotifyStateChanged("shop_purchase_finished");
        }
    }

    private static bool SyncLocalGoldLost(int goldLost)
    {
        if (Current.Value is not Buyer b) return true;
        b.Host.RelayShopMessage(b.Player.NetId, new GoldLostMessage { location = b.Location, goldLost = goldLost });
        return false;
    }

    private static bool SyncLocalObtainedCard(CardModel card) => RelayReward(RewardType.Card, card: card);
    private static bool SyncLocalObtainedRelic(RelicModel relic) => RelayReward(RewardType.Relic, relic: relic);
    private static bool SyncLocalObtainedPotion(PotionModel potion) => RelayReward(RewardType.Potion, potion: potion);

    private static bool RelayReward(RewardType type, CardModel? card = null, RelicModel? relic = null, PotionModel? potion = null)
    {
        if (Current.Value is not Buyer b) return true;
        b.Host.RelayShopMessage(b.Player.NetId, new RewardObtainedMessage
        {
            location = b.Location, rewardType = type, wasSkipped = false,
            cardModel = card, relicModel = relic, potionModel = potion
        });
        return false;
    }
}
#endif
