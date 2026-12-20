using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Debug;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2McpTeammate;

/// <summary>
/// Runtime adapter for the installed SpireAdvisor assembly. The adapter is reflection-based because the two mods are
/// released independently. It reuses SpireAdvisor's own Scanner and FrameSource, while selecting a virtual player's
/// seat and applying only actions that have a direct VirtualTeammateManager equivalent.
/// </summary>
public sealed class SpireAdvisorFrameBridge
{
    private sealed class ActionDescriptor
    {
        public int ChoiceIndex { get; init; } = -1;
        public bool DeclinesCardReward { get; init; }
        public uint? CombatCardId { get; init; }
        public string Verb { get; init; } = "";
        public string DecisionKind { get; init; } = "";
        public int SourceIndex { get; init; } = -1;
        public int TargetCombatId { get; init; } = -1;
        public int PotionSlot { get; init; } = -1;
        public string SourceKind { get; init; } = "";
        public uint ShopEntryId { get; init; }
        public int MapCol { get; init; } = -1;
        public int MapRow { get; init; } = -1;
        public bool HasTarget => TargetCombatId >= 0;
    }

    // Session and game objects are owned by the Godot thread. Only immutable request data crosses to TCP.
    private sealed class PeerSession
    {
        public RunState Run = null!;
        public VirtualBotInfo Bot = null!;
        public object FrameSource = null!;
        public object Scanner = null!;
        public int Episode;
        public int Step;
        public int PreviousAction = -1;
        public int PreviousStep = -1;
        public bool Pending;
        public string LastError = "";
        public ulong? AppliedHash;
        public uint? AppliedChoice;
        public object? AppliedRoom;
        public bool FinishedShopping;
        public long RetryAt;
    }

    private sealed record DecisionFrame(byte[] Bytes, ulong Hash, List<ActionDescriptor> Actions, int? RewardSetId, object? Prompt, uint? ChoiceId);

    private readonly Dictionary<ulong, PeerSession> _sessions = new();
    private Assembly? _assembly;
    private int _episode;

    public void Clear() => _sessions.Clear();

    public void TryRequest(VirtualBotInfo bot, LocalModelServiceManager service)
    {
        RunState? run = VirtualTeammateManager.GetCurrentRunState();
        Player? player = run?.GetPlayer(bot.PeerId);
        if (run == null || player == null || RunManager.Instance.RewardsSetSynchronizer == null)
        {
            bot.LocalModelState = "WaitingForDecision";
            bot.LocalModelDetail = "等待对局加载";
            return;
        }
        if (!_sessions.TryGetValue(bot.PeerId, out var session) || session.Run != run || session.Bot != bot)
        {
            session = new PeerSession { Run = run, Bot = bot, Episode = ++_episode };
            _sessions[bot.PeerId] = session;
        }
        if (session.Pending || Environment.TickCount64 < session.RetryAt) return;
        try
        {
            var mend = PlayerChoiceTracker.Instance.GetPendingForPeer(bot.PeerId)
                .FirstOrDefault(choice => choice.Source == PlayerChoiceTracker.MendSource);
            if (mend != null)
            {
                var target = SelectMendTarget(player, run.Players);
                Log.Info($"[{ModEntry.ModId}] camp mend from {bot.PeerId} to {target?.NetId} " +
                    $"({target?.Creature.CurrentHp}/{target?.Creature.MaxHp}, choice {mend.ChoiceId})", 0);
                VirtualTeammateManager.Instance.SubmitChoice(bot.PeerId, mend.ChoiceId, PlayerChoiceResult.FromPlayerId(target?.NetId));
                return;
            }
            if (session.Scanner == null) Initialize(session);
            int step = session.Step;
            var frame = BuildFrame(session, player, step);
            if (frame == null || (session.AppliedRoom == run.CurrentRoom && session.AppliedHash == frame.Hash && session.AppliedChoice == frame.ChoiceId)) return;
            var room = run.CurrentRoom;
            string role = player.Character.Id.Entry;
            string mode = run.GameMode.ToString();
            int flags = (int)GetMember(session.FrameSource, "CurrentResetFlags")!;
            int prev = session.PreviousAction, prevStep = session.PreviousStep;
            session.Step++;
            session.Pending = true;
            bot.LocalModelState = "Inferring";
            bot.LocalModelDetail = $"{role} · {frame.Actions[0].DecisionKind}";
            var task = Task.Run(() => service.GetClient().Infer(step, $"teammate/{bot.PeerId}", role, mode,
                frame.Bytes, prev, prevStep, flags, CancellationToken.None));
            _ = task.ContinueWith(result => MainThreadDispatcher.Post(() =>
            {
                session.Pending = false;
                if (!_sessions.TryGetValue(bot.PeerId, out var current) || current != session ||
                    VirtualTeammateManager.GetCurrentRunState() != run || run.CurrentRoom != room ||
                    bot.ControlMode != TeammateControlMode.LocalModel || !VirtualTeammateManager.Instance.GetBots().Contains(bot))
                    return;
                try
                {
                    var reply = result.GetAwaiter().GetResult();
                    if (reply["ok"]?.GetValue<bool>() != true)
                    {
                        string error = reply["error"]?.GetValue<string>() ?? "unknown inference error";
                        if (error == "reset_flags_mismatch" && reply["reset_flags"]?.GetValue<int>() is int rf &&
                            (bool)session.FrameSource.GetType().GetMethod("ApplyResetFlags")!.Invoke(session.FrameSource, new object[] { rf })!)
                            return;
                        throw new InvalidOperationException(error);
                    }
                    if (!string.Equals(reply["model_character"]?.GetValue<string>(), role, StringComparison.OrdinalIgnoreCase)
                        || reply["character_mismatch"]?.GetValue<bool>() == true)
                        throw new InvalidOperationException($"Unexpected model {reply["model_file"]} for {role}");
                    var fresh = BuildFrame(session, player, step);
                    if (fresh == null || fresh.Hash != frame.Hash || fresh.RewardSetId != frame.RewardSetId || fresh.Prompt != frame.Prompt || fresh.ChoiceId != frame.ChoiceId) return;
                    var best = (reply["actions"] as JsonArray)?.OfType<JsonObject>()
                        .FirstOrDefault(a => a["banned"]?.GetValue<bool>() != true);
                    int row = best?["row"]?.GetValue<int>() ?? -1;
                    if (row < 0 || row >= fresh.Actions.Count)
                        throw new InvalidOperationException("Model did not return a legal action");
                    var action = fresh.Actions[row];
                    if (action.CombatCardId != frame.Actions[row].CombatCardId) return;
                    if (action.DecisionKind == "CardSelect" && fresh.ChoiceId is uint selectId)
                    {
                        var selection = fresh.Prompt!;
                        var answer = (PlayerChoiceResult?)selection.GetType().GetMethod("ApplyRemote")!
                            .Invoke(selection, new object[] { action.Verb, action.SourceIndex });
                        if (answer != null) VirtualTeammateManager.Instance.SubmitChoice(bot.PeerId, selectId, answer);
                    }
                    else if (action.DecisionKind == "Bundle" && fresh.ChoiceId is uint bundleId)
                    {
                        if (action.Verb != "Skip" && (action.Verb != "ChooseOption" || action.SourceKind != "Bundle" ||
                            action.SourceIndex < 0 || action.SourceIndex != frame.Actions[row].SourceIndex)) return;
                        int bundleIndex = action.Verb == "Skip" ? -1 : action.SourceIndex;
                        VirtualTeammateManager.Instance.SubmitChoice(bot.PeerId, bundleId, PlayerChoiceResult.FromIndex(bundleIndex));
                    }
                    else if (fresh.ChoiceId is uint choiceId)
                    {
                        if (action.ChoiceIndex < 0 || action.ChoiceIndex != frame.Actions[row].ChoiceIndex) return;
                        VirtualTeammateManager.Instance.AnswerPlayerChoice(bot.PeerId, choiceId, "index", null, null,
                            new List<int> { action.ChoiceIndex }, null, null);
                        if (action.DeclinesCardReward) SetMember(fresh.Prompt!, "Declined", true);
                    }
                    else ApplyAction(bot, action, fresh.RewardSetId);
                    session.PreviousAction = row;
                    session.PreviousStep = step;
                    session.AppliedHash = fresh.Hash;
                    session.AppliedChoice = fresh.ChoiceId;
                    session.FinishedShopping = action is { DecisionKind: "Shop", Verb: "Proceed" };
                    session.AppliedRoom = room;
                    session.LastError = "";
                    bot.LocalModelState = "ModelReady";
                    bot.LocalModelDetail = $"{role} · {action.DecisionKind}/{action.Verb}";
                    Log.Info($"[{ModEntry.ModId}] local peer {bot.PeerId} step {step}: {bot.LocalModelDetail} ({reply["model_file"]})", 0);
                }
                catch (Exception ex) { ReportError(session, "DecisionError", ex); }
            }), TaskScheduler.Default);
        }
        catch (Exception ex) { ReportError(session, "FrameBridgeError", ex); }
    }

    private static Player? SelectMendTarget(Player owner, IEnumerable<Player> players)
    {
        var allies = players.Where(p => p != owner && p.Creature.IsAlive && p.Creature.MaxHp > 0).ToList();
        if (allies.Count == 0) return null;
        var lowest = allies.MinBy(p => (decimal)p.Creature.CurrentHp / p.Creature.MaxHp)!;
        return lowest.Creature.CurrentHp < lowest.Creature.MaxHp ? lowest : allies[Random.Shared.Next(allies.Count)];
    }

    private static void ReportError(PeerSession session, string state, Exception ex)
    {
        string detail = ex.GetBaseException().Message;
        session.Bot.LocalModelState = state;
        session.Bot.LocalModelDetail = detail;
        session.RetryAt = Environment.TickCount64 + 3000;
        if (detail != session.LastError)
            Log.Warn($"[{ModEntry.ModId}] local peer {session.Bot.PeerId}: {ex.GetBaseException()}", 0);
        session.LastError = detail;
    }

    private static void ApplyAction(VirtualBotInfo bot, ActionDescriptor action, int? rewardSetId)
    {
        var mgr = VirtualTeammateManager.Instance;
        switch (action.Verb)
        {
            case "PlayCard":
                mgr.PlayCard(bot.PeerId, action.CombatCardId ?? throw new InvalidOperationException("Card has no combat ID"), null, action.HasTarget ? (uint)action.TargetCombatId : null);
                return;
            case "UsePotion":
                mgr.UseOrDiscardPotion(bot.PeerId, (uint)action.PotionSlot, false, action.HasTarget ? (uint)action.TargetCombatId : null, null);
                return;
            case "DiscardPotion":
                mgr.UseOrDiscardPotion(bot.PeerId, (uint)action.PotionSlot, true, null, null);
                return;
            case "EndTurn":
                mgr.EndTurn(bot.PeerId, false);
                return;
            case "UndoEndTurn":
                mgr.EndTurn(bot.PeerId, true);
                return;
            case "Travel":
                if (action.MapCol >= 0 && action.MapRow >= 0) mgr.VoteMapCoord(bot.PeerId, action.MapCol, action.MapRow);
                return;
            case "ChooseOption":
                if (action.DecisionKind == "Event") mgr.ChooseEventOption(bot.PeerId, (uint)action.SourceIndex);
                else if (action.DecisionKind == "Rest") mgr.ChooseRestSiteOption(bot.PeerId, (uint)action.SourceIndex);
                else if (action.SourceKind == "Reward")
                {
                    mgr.SelectReward(bot.PeerId, rewardSetId!.Value, action.SourceIndex);
                }
                else if (action.SourceKind == "ShopEntry")
                    mgr.PurchaseShopEntry(bot.PeerId, action.ShopEntryId != 0 ? action.ShopEntryId : (uint)action.SourceIndex);
                else if (action.SourceKind == "TreasureRelic")
                    mgr.PickTreasureRelic(bot.PeerId, action.SourceIndex);
                else throw new NotSupportedException($"Unknown {action.DecisionKind} option {action.SourceKind}");
                return;
            case "Skip":
                if (action.DecisionKind == "Treasure") { mgr.PickTreasureRelic(bot.PeerId, null); return; }
                throw new NotSupportedException($"Skip is not mapped for {action.DecisionKind}.");
            case "Proceed":
                if (action.DecisionKind == "Reward" && rewardSetId.HasValue) { mgr.SkipRewardSet(bot.PeerId, rewardSetId.Value); return; }
                if (action.DecisionKind == "Rest") { mgr.SkipRestSite(bot.PeerId); return; }
                if (action.DecisionKind == "Shop" || action.DecisionKind == "Treasure") return;
                throw new NotSupportedException($"Proceed is not mapped for {action.DecisionKind}.");
            default:
                throw new NotSupportedException($"Unsupported SpireAdvisor verb {action.Verb} in {action.DecisionKind}.");
        }
    }

    private static DecisionFrame? BuildFrame(PeerSession session, Player player, int step)
    {
        var bot = session.Bot;
        var rewards = CombatManager.Instance.IsInProgress ? null :
            StateObserver.GetTopRewardSet(RunManager.Instance.RewardsSetSynchronizer, player);
        object scan = session.Scanner.GetType().GetMethod("ScanTeammate")!.Invoke(session.Scanner,
            new object?[] { player, rewards, bot.MapMode == TeammateMapMode.IndependentVote })!;
        var rewardPrompt = GetMember(scan, "RewardPrompt");
        var bundlePrompt = GetMember(scan, "BundlePrompt");
        var prompt = rewardPrompt ?? bundlePrompt ?? GetMember(scan, "Selection");
        uint? choiceId = (uint?)GetMember(prompt, bundlePrompt == null ? "ChoiceId" : "RemoteChoiceId");
        var pending = PlayerChoiceTracker.Instance.GetPendingForPeer(bot.PeerId);
        if (choiceId.HasValue ? !pending.Any(p => p.ChoiceId == choiceId) : pending.Count > 0)
        {
            bot.LocalModelState = "WaitingForDecision";
            bot.LocalModelDetail = $"等待队友选项 {string.Join(", ", pending.Select(p => $"{p.ChoiceId} {p.Source}"))}";
            return null;
        }
        if (GetMember(scan, "State")?.ToString() != "Ask")
        {
            bot.LocalModelState = "WaitingForDecision";
            bot.LocalModelDetail = GetMember(scan, "Note")?.ToString() ?? "";
            return null;
        }
        var decision = GetMember(scan, "Decision")!;
        // The host's purchases change the frame even after this seat chose to leave.
        // Keep scanning for card prompts and independent map votes while the shop is open.
        if (GetMember(decision, "Kind")?.ToString() == "Shop" &&
            ((session.FinishedShopping && session.AppliedRoom == session.Run.CurrentRoom) ||
             RunManager.Instance.MapSelectionSynchronizer.GetVote(player).HasValue))
        {
            bot.LocalModelState = "WaitingForDecision";
            bot.LocalModelDetail = "购物结束，等待离店";
            return null;
        }
        var options = GetMember(GetMember(session.FrameSource, "Encoder"), "Options")!;
        SetMember(options, "ViewMode", 1);
        SetMember(options, "ViewSeat", (int)GetMember(decision, "ActingSeat")!);
        var type = session.FrameSource.GetType();
        var bytes = (byte[])type.GetMethod("Encode")!.Invoke(session.FrameSource,
            new object[] { decision, session.Episode, step, 0 })!;
        var hash = (ulong)type.GetMethod("ContentHash")!.Invoke(null, new object[] { bytes })!;
        return new DecisionFrame(bytes, hash, DescribeActions(decision, rewardPrompt), rewards?.Id, prompt, choiceId);
    }

    private static List<ActionDescriptor> DescribeActions(object decision, object? prompt)
    {
        var result = new List<ActionDescriptor>();
        var actions = (IEnumerable)GetMember(decision, "Actions")!;
        string kind = GetMember(decision, "Kind")?.ToString() ?? "";
        foreach (object action in actions)
        {
            object source = GetMember(action, "Source")!;
            object target = GetMember(action, "Target")!;
            string verb = GetMember(action, "Verb")?.ToString() ?? "";
            int sourceIndex = Convert.ToInt32(GetMember(source, "Index") ?? -1);
            int targetId = -1;
            if (GetMember(target, "Object") is Creature creature)
            {
                uint? combatId = creature.CombatId;
                if (combatId.HasValue) targetId = (int)combatId.Value;
            }
            int potion = string.Equals(GetMember(source, "Kind")?.ToString(), "PotionSlot", StringComparison.Ordinal)
                ? sourceIndex : -1;
            string sourceKind = GetMember(source, "Kind")?.ToString() ?? "";
            uint shopEntryId = 0;
            if (sourceKind == "ShopEntry")
            {
                object? entry = GetMember(source, "Object");
                object? id = GetMember(entry, "Id") ?? GetMember(entry, "id") ?? GetMember(entry, "EntryId") ?? GetMember(entry, "entryId");
                if (id != null) uint.TryParse(id.ToString(), out shopEntryId);
            }
            int col = -1;
            int row = -1;
            if (GetMember(source, "Object") is object mapPoint)
            {
                object? coord = GetMember(mapPoint, "coord");
                col = Convert.ToInt32(GetMember(coord, "col") ?? -1);
                row = Convert.ToInt32(GetMember(coord, "row") ?? -1);
            }
            result.Add(new ActionDescriptor
            {
                ChoiceIndex = prompt == null ? -1 : (int)prompt.GetType().GetMethod("ChoiceIndex")!.Invoke(prompt, new[] { action })!,
                DeclinesCardReward = sourceKind == "CardRewardAlt" &&
                    GetMember(GetMember(source, "Object"), "AfterSelected")?.ToString() == "EndSelectionAndDoNotCompleteReward",
                CombatCardId = verb == "PlayCard" && GetMember(source, "Object") is CardModel card &&
                    NetCombatCardDb.Instance.TryGetCardId(card, out uint cardId) ? cardId : null,
                Verb = verb,
                DecisionKind = kind,
                SourceIndex = sourceIndex,
                TargetCombatId = targetId,
                PotionSlot = potion,
                SourceKind = sourceKind,
                ShopEntryId = shopEntryId,
                MapCol = col,
                MapRow = row
            });
        }
        return result;
    }

    internal static Assembly? FindAdvisor() =>
        AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "SpireAdvisor");

    internal static Type GetScannerType(Assembly advisor)
    {
        var scanner = advisor.GetType("SpireAdvisor.Decisions.Scanner");
        if (scanner?.GetMethod("ScanTeammate") == null)
            throw new InvalidOperationException("请安装支持本地队友的 SpireAdvisor 多人版。");
        return scanner;
    }

    private void Initialize(PeerSession session)
    {
        _assembly ??= FindAdvisor()
            ?? throw new InvalidOperationException("SpireAdvisor 未加载");
        var scannerType = GetScannerType(_assembly);
        var frameType = _assembly.GetType("SpireAdvisor.Advisor.FrameSource", throwOnError: true)!;
        var vocab = Path.Combine(Path.GetDirectoryName(_assembly.Location)!, "vocab");
        string gameVersion = ReleaseInfoManager.Instance?.ReleaseInfo?.Version ?? "unknown";
        session.FrameSource = Activator.CreateInstance(frameType, vocab, gameVersion)!;
        frameType.GetMethod("ApplyResetFlags")!.Invoke(session.FrameSource, new object[] { 134216475 });
        session.Scanner = Activator.CreateInstance(scannerType, session.FrameSource)!;
    }

    private static object? GetMember(object? instance, string name)
    {
        if (instance == null) return null;
        Type type = instance.GetType();
        FieldInfo? field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (field != null) return field.GetValue(instance);
        PropertyInfo? property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return property?.GetValue(instance);
    }

    private static void SetMember(object instance, string name, object value)
    {
        Type type = instance.GetType();
        FieldInfo? field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (field != null && !field.IsInitOnly) { field.SetValue(instance, value); return; }
        PropertyInfo? property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (property?.CanWrite == true) property.SetValue(instance, value);
    }
}
