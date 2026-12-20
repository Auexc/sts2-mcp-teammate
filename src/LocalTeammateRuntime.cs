using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Runs;

namespace Sts2McpTeammate;

public enum TeammateControlMode
{
    Mcp,
    LocalModel,
    SimpleRule
}

public enum TeammateMapMode
{
    FollowHost,
    IndependentVote
}

public sealed class LocalTeammateSlotConfig
{
    public int Slot { get; set; }
    public string Name { get; set; } = "本地队友";
    public string Role { get; set; } = "DEFECT";
    public TeammateControlMode ControlMode { get; set; } = TeammateControlMode.LocalModel;
    public TeammateMapMode MapMode { get; set; } = TeammateMapMode.FollowHost;
    public bool Enabled { get; set; } = true;
    public bool FallbackToLocalModel { get; set; } = true;
}

public sealed record LocalModelServiceSnapshot(
    bool Connected,
    bool OwnedProcess,
    string State,
    string Detail,
    IReadOnlyList<string> Models,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Small protocol client for the already-installed SpireAdvisor server. It deliberately exposes health and
/// model discovery independently from frame inference so the game never blocks on Python or TCP I/O.
/// </summary>
public sealed class SpireAdvisorTcpClient : IDisposable
{
    internal (string Host, int Port) Endpoint { get; }
    internal bool RequireTeammateSupport { get; init; }
    private readonly object _sync = new();
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private long _requestId;

    public SpireAdvisorTcpClient(string host, int port)
    {
        Endpoint = (host, port);
    }

    public bool IsConnected
    {
        get { lock (_sync) return _tcp?.Connected == true && _stream != null; }
    }

    public JsonObject Hello(CancellationToken cancellationToken) => Call(new JsonObject
    {
        ["op"] = "hello",
        ["client"] = "Sts2McpTeammate/" + ModEntry.ModVersion
    }, Array.Empty<byte>(), cancellationToken);

    public JsonObject ListModels(bool refresh, CancellationToken cancellationToken) => Call(new JsonObject
    {
        ["op"] = "list_models",
        ["refresh"] = refresh
    }, Array.Empty<byte>(), cancellationToken);

    public JsonObject Infer(long id, string game, string character, string gameMode, byte[] frame, int previousAction, int previousStepId, int resetFlags, CancellationToken cancellationToken) => Call(new JsonObject
    {
        ["op"] = "infer_teammate",
        ["character"] = character,
        ["game_mode"] = gameMode,
        ["id"] = id,
        ["game"] = game,
        ["prev_action"] = previousAction,
        ["prev_step_id"] = previousStepId,
        ["reset_flags"] = resetFlags,
        ["peek"] = false
    }, frame, cancellationToken);

    public void Connect(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (IsConnected) return;
            Dispose();
            try
            {
                _tcp = new TcpClient { NoDelay = true };
                _tcp.ConnectAsync(Endpoint.Host, Endpoint.Port, cancellationToken).GetAwaiter().GetResult();
                _stream = _tcp.GetStream();
                _stream.ReadTimeout = _stream.WriteTimeout = 5000;
                var hello = Hello(cancellationToken);
                if (hello["ok"]?.GetValue<bool>() != true || hello["server"]?.GetValue<string>() != "advisor/1")
                    throw new InvalidDataException($"端口 {Endpoint.Port} 未返回有效的 SpireAdvisor 握手。");
                if (RequireTeammateSupport && hello["supports_infer_teammate"]?.GetValue<bool>() != true)
                    throw new InvalidDataException("当前推理服务缺少 infer_teammate，请启动配套的 SpireAdvisor 多人版服务。");
                _stream.ReadTimeout = 120000; // First inference can load a role checkpoint from disk.
            }
            catch
            {
                Dispose();
                throw;
            }
        }
    }

    public JsonObject Call(JsonObject header, byte[] frame, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!IsConnected)
                Connect(cancellationToken);

            header["id"] ??= Interlocked.Increment(ref _requestId);
            byte[] json = Encoding.UTF8.GetBytes(header.ToJsonString());
            byte[] payload = new byte[4 + json.Length + frame.Length];
            BitConverter.GetBytes(json.Length).CopyTo(payload, 0);
            Buffer.BlockCopy(json, 0, payload, 4, json.Length);
            Buffer.BlockCopy(frame, 0, payload, 4 + json.Length, frame.Length);
            try
            {
                WriteMessage(payload);
                byte[] response = ReadMessage(cancellationToken);
                return JsonNode.Parse(response) as JsonObject ?? throw new InvalidDataException("Invalid SpireAdvisor response");
            }
            catch
            {
                Dispose();
                throw;
            }
        }
    }

    private void WriteMessage(byte[] payload)
    {
        if (_stream == null) throw new IOException("SpireAdvisor stream is unavailable.");
        byte[] length = BitConverter.GetBytes(payload.Length);
        _stream.Write(length, 0, length.Length);
        _stream.Write(payload, 0, payload.Length);
        _stream.Flush();
    }

    private byte[] ReadMessage(CancellationToken cancellationToken)
    {
        if (_stream == null) throw new IOException("SpireAdvisor stream is unavailable.");
        byte[] length = ReadExactly(4, cancellationToken);
        int size = BitConverter.ToInt32(length, 0);
        if (size <= 0 || size > 64 * 1024 * 1024)
            throw new InvalidDataException("Invalid SpireAdvisor response length " + size);
        return ReadExactly(size, cancellationToken);
    }

    private byte[] ReadExactly(int length, CancellationToken cancellationToken)
    {
        if (_stream == null) throw new IOException("SpireAdvisor stream is unavailable.");
        byte[] result = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int read = _stream.Read(result, offset, length - offset);
            if (read <= 0) throw new IOException("SpireAdvisor closed the connection.");
            offset += read;
        }
        return result;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            try { _stream?.Dispose(); } catch { }
            try { _tcp?.Dispose(); } catch { }
            _stream = null;
            _tcp = null;
        }
    }
}

public sealed class LocalModelServiceManager : IDisposable
{
    private readonly object _sync = new();
    private readonly string _dataDir;
    private Process? _ownedProcess;
    private SpireAdvisorTcpClient? _client;
    private Func<(string Host, int Port)?>? _managedEndpoint;
    private bool _disposed;
    private volatile LocalModelServiceSnapshot _snapshot = new(false, false, "Stopped", "", Array.Empty<string>(), DateTimeOffset.UtcNow);

    public LocalModelServiceManager(string dataDir)
    {
        _dataDir = dataDir;
    }

    public LocalModelServiceSnapshot Snapshot => _snapshot;

    public IReadOnlyList<string> GetModelFiles()
    {
        var dirs = GetModelDirectories();
        var files = new List<string>();
        foreach (string dir in dirs)
        {
            try
            {
                if (Directory.Exists(dir))
                    files.AddRange(Directory.EnumerateFiles(dir, "*.pt", SearchOption.TopDirectoryOnly));
            }
            catch (Exception ex) { Log.Warn($"[{ModEntry.ModId}] Model scan failed for '{dir}': {ex.Message}", 0); }
        }
        return files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public IReadOnlyList<string> GetModelDirectories()
    {
        var dirs = new List<string>();
        string configured = ModEntry.Config.LocalModelModelsDirectory?.Trim() ?? "";
        if (!string.IsNullOrWhiteSpace(configured)) dirs.Add(configured);
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpireAdvisor", "models");
        dirs.Add(local);
        return dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public Task<LocalModelServiceSnapshot> EnsureReadyAsync(bool refreshModels, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            TryGetClient(refreshModels, cancellationToken);
            return Snapshot;
        }, cancellationToken);

    public async Task<LocalModelServiceSnapshot> RescanAsync(CancellationToken cancellationToken)
    {
        UpdateSnapshot(false, _ownedProcess != null, "Scanning", "正在重新扫描本地模型", Snapshot.Models);
        return await EnsureReadyAsync(true, cancellationToken).ConfigureAwait(false);
    }

    private void EnsureProcessStarted()
    {
        if (CanConnect(ModEntry.Config.LocalModelPort, 250)) return;
        if (_ownedProcess != null && !_ownedProcess.HasExited) return;

        string? script = FindServerScript();
        if (script == null)
            throw new FileNotFoundException("未找到 SpireAdvisor server\\start_server.ps1。");

        string extra = string.Join(Path.PathSeparator, GetModelDirectories().Where(Directory.Exists));
        string? primary = ModEntry.Config.LocalModelModelsDirectory?.Trim();
        if (string.IsNullOrWhiteSpace(primary)) primary = GetModelDirectories().FirstOrDefault() ?? "";

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(script) ?? _dataDir,
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -ModelsDir \"{primary}\" -ExtraModelsDirs \"{extra}\" -Port {ModEntry.Config.LocalModelPort} -ParentPid {Process.GetCurrentProcess().Id}"
        };
        _ownedProcess = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 SpireAdvisor 推理服务。");
        UpdateSnapshot(false, true, "Starting", "正在启动 SpireAdvisor 推理服务", GetModelFiles());
    }

    private string? FindServerScript()
    {
        string modDir = Path.GetDirectoryName(typeof(ModEntry).Assembly.Location)!;
        string script = Path.GetFullPath(Path.Combine(modDir, "..", "SpireAdvisor", "server", "start_server.ps1"));
        return File.Exists(script) ? script : null;
    }

    private (string Host, int Port)? GetManagedEndpoint()
    {
        if (_managedEndpoint != null) return _managedEndpoint();
        var advisor = SpireAdvisorFrameBridge.FindAdvisor();
        if (advisor == null) return null;
        SpireAdvisorFrameBridge.GetScannerType(advisor);
        // Older multiplayer builds only support the manually configured port.
        var endpoint = advisor.GetType("SpireAdvisor.Entry")?.GetProperty("LocalTeammateEndpoint");
        _managedEndpoint = endpoint?.GetMethod?.CreateDelegate<Func<(string, int)?>>();
        return _managedEndpoint?.Invoke();
    }

    internal SpireAdvisorTcpClient GetClient() =>
        TryGetClient(false, CancellationToken.None) ?? throw new IOException(Snapshot.Detail);

    // Called only on a worker. The advisor can move its managed server after a port collision or restart.
    private SpireAdvisorTcpClient? TryGetClient(bool refreshModels, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                var managed = GetManagedEndpoint();
                var endpoint = managed ?? (Host: "127.0.0.1", Port: ModEntry.Config.LocalModelPort);
                bool requireSupport = _managedEndpoint != null;
                if (_client == null || _client.Endpoint != endpoint || _client.RequireTeammateSupport != requireSupport)
                {
                    _client?.Dispose();
                    _client = new SpireAdvisorTcpClient(endpoint.Host, endpoint.Port)
                    {
                        RequireTeammateSupport = requireSupport
                    };
                }
                if (_client.IsConnected && Snapshot.Connected && !refreshModels) return _client;
                if (managed == null && !_client.IsConnected) EnsureProcessStarted();
                _client.Connect(cancellationToken);
                var response = _client.ListModels(refreshModels, cancellationToken);
                if (response["ok"]?.GetValue<bool>() != true || response["available_models"] is not JsonArray)
                    throw new InvalidDataException(response["error"]?.GetValue<string>() ?? "SpireAdvisor 未返回模型列表。");
                UpdateSnapshot(true, _ownedProcess != null, "Ready", $"已连接 {endpoint.Host}:{endpoint.Port}", ParseModelNames(response));
                return _client;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                UpdateSnapshot(false, _ownedProcess != null, "Error", ex.Message, GetModelFiles());
                return null;
            }
        }
    }

    private static bool CanConnect(int port, int timeoutMs)
    {
        try
        {
            using var tcp = new TcpClient();
            return tcp.ConnectAsync("127.0.0.1", port).Wait(timeoutMs) && tcp.Connected;
        }
        catch { return false; }
    }

    private static IReadOnlyList<string> ParseModelNames(JsonObject response)
    {
        var names = new List<string>();
        if (response["available_models"] is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                if (item is JsonValue value && value.TryGetValue<string>(out string? text) && !string.IsNullOrWhiteSpace(text))
                    names.Add(text);
                else if (item is JsonObject obj && obj["file"]?.GetValue<string>() is string file)
                    names.Add(file);
            }
        }
        return names;
    }

    private void UpdateSnapshot(bool connected, bool owned, string state, string detail, IReadOnlyList<string> models)
    {
        _snapshot = new LocalModelServiceSnapshot(connected, owned, state, detail, models, DateTimeOffset.UtcNow);
        ModEntry.RaiseLocalModelStateChanged();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            try { _client?.Dispose(); } catch { }
            _client = null;
            if (_ownedProcess != null)
            {
                try { if (!_ownedProcess.HasExited) _ownedProcess.Kill(true); } catch { }
                try { _ownedProcess.Close(); } catch { }
                _ownedProcess = null;
            }
            _snapshot = new LocalModelServiceSnapshot(false, false, "Stopped", "", Array.Empty<string>(), DateTimeOffset.UtcNow);
        }
    }
}

/// <summary>
/// Runtime controller for configured virtual teammates. The simple-rule path is fully local and safe to use while
/// the SpireNet frame adapter is unavailable. Local-model slots expose service health and remain ready for the frame
/// bridge, while automatically falling back to rules only when the user selected SimpleRule.
/// </summary>
public sealed class LocalTeammateRuntime : IDisposable
{
    public static LocalTeammateRuntime Instance { get; } = new();

    private readonly object _sync = new();
    private readonly Dictionary<ulong, DateTimeOffset> _lastAction = new();
    private readonly SpireAdvisorFrameBridge _frameBridge = new();
    private Task? _serviceStartTask;
    private bool _started;

    public LocalModelServiceManager? Service { get; private set; }

    public void Start(string dataDir)
    {
        lock (_sync)
        {
            if (_started) return;
            _started = true;
            Service = new LocalModelServiceManager(dataDir);
        }
    }

    public void EnsureConfiguredBots()
    {
        if (!ModEntry.Config.LocalModelEnabled) return;
        var mgr = VirtualTeammateManager.Instance;
        if (mgr.ActiveStartLobby?.NetService is not NetHostGameService &&
            mgr.ActiveLoadLobby?.NetService is not NetHostGameService) return;

        int wanted = Math.Clamp(ModEntry.Config.LocalModelTeammateCount, 0, 3);
        var slots = ModEntry.Config.LocalTeammateSlots ?? new List<LocalTeammateSlotConfig>();
        while (slots.Count < wanted)
            slots.Add(new LocalTeammateSlotConfig { Slot = slots.Count, Name = $"本地队友 {slots.Count + 1}" });

        var existing = mgr.GetBots().ToList();
        for (int i = existing.Count; i < wanted; i++)
        {
            LocalTeammateSlotConfig slot = slots[i];
            if (!slot.Enabled) continue;
            try
            {
                var bot = mgr.SpawnTeammate(slot.Name, slot.Role, ready: true);
                bot.ControlMode = slot.ControlMode;
                bot.MapMode = slot.MapMode;
                bot.FallbackToLocalModel = slot.FallbackToLocalModel;
            }
            catch (Exception ex) { Log.Warn($"[{ModEntry.ModId}] Auto-spawn local teammate failed: {ex.Message}", 0); }
        }
        if (wanted > 0 && Service != null && ModEntry.Config.LocalModelAutoStart)
            _serviceStartTask = Service.EnsureReadyAsync(false, CancellationToken.None);
    }

    public void Tick()
    {
        // FollowHost is a synchronization policy, not a model decision. Mirror the host vote before asking any
        // local model for a frame so a multi-branch map can never stall waiting for an unavailable map UI.
        VirtualTeammateManager.Instance.TryFollowHostMapVoteForAllBots("local_runtime_tick");
        var run = VirtualTeammateManager.GetCurrentRunState();
        if (run != null && VirtualTeammateManager.CanVoteNextActNow(run))
            VirtualTeammateManager.Instance.TryAutoVoteNextActForAllBots("local_runtime_tick");
        var mcp = ModEntry.Server?.GetConnectionSnapshot();
        foreach (VirtualBotInfo bot in VirtualTeammateManager.Instance.GetBots())
        {
            TeammateControlMode mode = bot.ControlMode;
            if (ModEntry.Config.LocalModelEnabled && mode == TeammateControlMode.Mcp && bot.FallbackToLocalModel
                && (mcp == null || !mcp.IsRunning || mcp.ActiveSessions == 0))
            {
                bot.ControlMode = TeammateControlMode.LocalModel;
                bot.LocalModelState = "McpDisconnected";
                mode = bot.ControlMode;
            }
            if (mode == TeammateControlMode.Mcp) continue;
            if (mode == TeammateControlMode.SimpleRule)
            {
                TryRunSimpleRule(bot);
                continue;
            }
            var service = Service;
            if (service?.Snapshot.Connected == true)
            {
                _frameBridge.TryRequest(bot, service);
                continue;
            }
            bot.LocalModelState = "ServiceUnavailable";
            if (service == null || !ModEntry.Config.LocalModelAutoStart || _serviceStartTask?.IsCompleted == false)
                continue;
            var snapshot = service.Snapshot;
            bool retry = snapshot.State == "Error" && DateTimeOffset.UtcNow - snapshot.UpdatedAt >= TimeSpan.FromSeconds(2);
            if (snapshot.State == "Stopped" || retry)
                _serviceStartTask = service.EnsureReadyAsync(false, CancellationToken.None);
        }
    }

    public async Task<LocalModelServiceSnapshot> RescanAsync()
    {
        Start(ModEntry.GetDataDirectory());
        LocalModelServiceSnapshot result = Service == null
            ? new LocalModelServiceSnapshot(false, false, "Stopped", "服务尚未初始化", Array.Empty<string>(), DateTimeOffset.UtcNow)
            : await Service.RescanAsync(CancellationToken.None).ConfigureAwait(false);
        foreach (VirtualBotInfo bot in VirtualTeammateManager.Instance.GetBots())
        {
            if (bot.ControlMode == TeammateControlMode.LocalModel)
                bot.LocalModelState = result.Connected ? "WaitingForDecision" : "ServiceUnavailable";
        }
        return result;
    }

    internal void OnHostStopped()
    {
        _frameBridge.Clear();
        _lastAction.Clear();
    }

    private void TryRunSimpleRule(VirtualBotInfo bot)
    {
        RunState? run = VirtualTeammateManager.GetCurrentRunState();
        Player? player = run?.GetPlayer(bot.PeerId);
        var combat = run?.CurrentRoom as MegaCrit.Sts2.Core.Rooms.CombatRoom;
        var pcs = player?.PlayerCombatState;
        if (player == null || combat?.CombatState == null || pcs?.Hand?.Cards == null || !player.Creature.IsAlive)
            return;
        if (CombatManager.Instance?.IsInProgress != true || CombatManager.Instance.IsPlayerReadyToEndTurn(player))
            return;
        if (_lastAction.TryGetValue(bot.PeerId, out DateTimeOffset previous) && (DateTimeOffset.UtcNow - previous).TotalMilliseconds < 300)
            return;

        CardModel? chosen = pcs.Hand.Cards
            .Where(c => c != null && c.EnergyCost != null)
            .Where(c => c.EnergyCost!.CostsX || SafeCost(c) <= pcs.Energy)
            .OrderByDescending(c => IsDefensive(c))
            .ThenByDescending(c => IsAttack(c))
            .ThenBy(c => SafeCost(c))
            .FirstOrDefault();
        try
        {
            if (chosen != null)
            {
                uint? target = chosen.TargetType == TargetType.AnyEnemy
                    ? combat.CombatState.Enemies.FirstOrDefault(e => e.IsAlive && e.IsHittable)?.CombatId
                    : null;
                int handIndex = -1;
                for (int i = 0; i < pcs.Hand.Cards.Count; i++)
                {
                    if (ReferenceEquals(pcs.Hand.Cards[i], chosen))
                    {
                        handIndex = i;
                        break;
                    }
                }
                if (handIndex < 0) return;
                VirtualTeammateManager.Instance.PlayCard(bot.PeerId, null, handIndex, target);
            }
            else
            {
                VirtualTeammateManager.Instance.EndTurn(bot.PeerId, false);
            }
            _lastAction[bot.PeerId] = DateTimeOffset.UtcNow;
        }
        catch (Exception ex)
        {
            _lastAction[bot.PeerId] = DateTimeOffset.UtcNow;
            Log.Debug($"[{ModEntry.ModId}] simple-rule action skipped for {bot.PeerId}: {ex.Message}", 0);
        }
    }

    private static int SafeCost(CardModel card)
    {
        try { return card.EnergyCost?.GetResolved() ?? 99; } catch { return 99; }
    }

    private static bool IsDefensive(CardModel card)
    {
        string text = (card.Title + " " + card.Description).ToLowerInvariant();
        return text.Contains("block") || text.Contains("防御") || text.Contains("格挡");
    }

    private static bool IsAttack(CardModel card)
    {
        try { return card.TargetType != TargetType.Self && card.TargetType != TargetType.AllAllies; } catch { return false; }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            try { Service?.Dispose(); } catch { }
            Service = null;
            OnHostStopped();
            _started = false;
        }
    }
}
