using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Mirror;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using UnityEngine;

namespace Tomorin
{
    public struct RoomStatus : NetworkMessage
    {
        public long Total, Drawn, NextStone, Scanned, Crushed, Money, Rate, Discovery;
        public bool TargetDestroyed;
        public int Tech, Talents, Blocked, FirstBlocked;
        public uint Nodes;
    }

    public struct RoomWelcome : NetworkMessage { public int Player; public byte Avatar; public PoseRequest Pose; }
    public struct LayoutPatch : NetworkMessage { public DeviceLayout Device; public bool Remove; public Vector3[] LinkWaypoints; }
    public struct DeviceMotion : NetworkMessage { public int Id; public double At; public float[] Progress; }
    public struct RoomReady : NetworkMessage { }
    public struct RoomProfileRequested : NetworkMessage { }
    public struct PlayerLeaving : NetworkMessage { public PoseRequest Pose; }
    public struct PlayerLeaveAcknowledged : NetworkMessage { }
    public struct UtilityPatch : NetworkMessage { public FacilityState[] States; }
    public struct ProductionPatch : NetworkMessage { public ProductionEntry[] Entries; }
    public struct ProductionEntry { public int Id; public long Amount; public ProductionCue Cue; }
    public struct StonePatch : NetworkMessage { public long[] Removed; }
    public struct PlayerDeparture : NetworkMessage { public int Player; }
    public enum PlayerMotion : byte { Idle, Walk, Run, Jump, Crouch }
    public struct PoseRequest : NetworkMessage
    {
        public Vector3 Position;
        public float Yaw, Pitch;
        public PlayerMotion Motion;
        public byte Slot;
        public bool Crouching;
    }
    public struct PlayerName : NetworkMessage { public string Value; }
    public struct InventoryProfile : NetworkMessage { public string Id; }
    public struct PlayerPose : NetworkMessage
    {
        public int Player;
        public Vector3 Position;
        public float Yaw;
        public bool Holding;
        public PlayerMotion Motion;
        public string Name;
        public byte Avatar;
    }

    public struct WorkRequest : NetworkMessage
    {
        public uint Sequence;
        public byte Slot;
        public float EyeHeight, DropCharge;
        public long Stone;
        public Work Action;
        public Device Device;
        public WorkshopItem Item;
        public int Level, From, To, BuildSlot;
        public bool Rotated;
        public Vector3 Position, End;
        public Vector3[] LinkWaypoints;
        public float Yaw, Pitch;
    }

    public struct WorkResult : NetworkMessage { public string Notice; public string[] Slots; public InventoryItem[] Items; }
    public struct CrusherThrow : NetworkMessage
    {
        public Vector3 Origin, Target;
        public Quaternion StartRotation;
        public long Stone;
        public double StartedAt;
        public float Scale;
        public bool FromBelt, InHopper, ImpactOnly;
    }

    [Serializable]
    public struct DroppedStone : NetworkMessage
    {
        public long Id;
        public Vector3 Origin, Position, Velocity;
        public Quaternion Rotation;
        public double StartedAt;
        public float FlightTime;
        public bool Remove, Physical, Settled, FromBelt, PlayerDropped;
        public WorkshopItem Item;

        private const float Gravity = 9.81f;

        public bool HasLanded(double now) => Physical ? Settled :
            now - StartedAt >= FlightTime && PositionAt(now).y <= Position.y;

        public Vector3 PositionAt(double now)
        {
            if (Physical)
                return Position;
            float elapsed = Mathf.Max(0, (float)(now - StartedAt));
            if (elapsed < FlightTime)
                return ProjectilePoint(Origin, Velocity, elapsed);
            Vector3 impact = ProjectilePoint(Origin, Velocity, FlightTime);
            float fall = elapsed - FlightTime;
            return new Vector3(Position.x, Mathf.Max(Position.y, impact.y - .5f * Gravity * fall * fall), Position.z);
        }

        internal static Vector3 ProjectilePoint(Vector3 origin, Vector3 velocity, float time) =>
            origin + velocity * time - Vector3.up * (.5f * Gravity * time * time);
    }

    public sealed class WorkshopNetwork : NetworkManager
    {
        private sealed class Participant
        {
            public Vector3 Position;
            public float Yaw, Pitch;
            public bool Crouching;
            public float LastMovement;
            public uint Sequence;
            public byte Slot;
            public string[] Slots;
            public InventoryItem[] Items;
            public string InventoryOwner;
            public byte Avatar;
            public bool Leaving;
            public PlayerMotion Motion;
            public string Name;
        }

        private readonly Dictionary<int, Participant> participants = new();
        private readonly Dictionary<int, DeviceLayout> sentLayouts = new();
        private readonly List<int> removed = new();
        private readonly Dictionary<long, DroppedStone> serverDrops = new();
        private readonly List<long> pickupCandidates = new();
        private readonly Dictionary<long, (Rigidbody Body, int Source)> groundBodies = new();
        private readonly Dictionary<int, List<long>> outletRocks = new();
        private readonly List<DeviceLayout> crusherIntakes = new();
        private readonly List<long> crushedDrops = new();
        private const float DropTraceRadius = .12f;
        internal const float GroundRockScale = .12f;
        internal const float BeltRockScale = .08f;
        internal const float CrusherFeedDuration = (FactorySimulation.StarterCrushTicks - .5f) / FactorySimulation.TickRate;
        internal static readonly Vector3 HeldItemPosition = new(.135f, -.094f, .27f);
        private static readonly Vector3 ThrowOffset = HeldItemPosition + new Vector3(0, .025f, .13f);
        private const double DropPickupDelay = 1.1;
        internal const float ManualPickupReach = 2f;
        private const int RocksPerOutlet = 16;
        private readonly HashSet<int> activeDevices = new();
        private FactorySimulation simulation;
        private RelayTransport relay;
        private float nextTick, nextStatus, nextPose, nextSave, connectUntil;
        private float leaveDeadline = float.PositiveInfinity;
        private PoseRequest localPose;
        private bool quitAfterLeave;
        private float nextBeltDropSync;
        private StonePile serverPile;
        private int previousRevision;
        private long previousDiscovery;
        private long scansAtLastStatus;
        private float lastStatusTime;
        private uint sequence;
        private bool requiresRelay, closing, openingRelay, upgradingRelay;
        private int saveSlot = -1;
        private int roomGeneration;
        public bool Online => requiresRelay;
        public bool OpeningRelay => openingRelay || upgradingRelay;
        public bool SimulationPaused { get; set; }
        private string pendingCode;

        public readonly Dictionary<int, DeviceLayout> Layouts = new();
        internal readonly Dictionary<int, Vector3[]> LinkWaypoints = new();
        public readonly Dictionary<int, PlayerPose> Players = new();
        public readonly Dictionary<int, DeviceMotion> DeviceMotions = new();
        public readonly Dictionary<long, DroppedStone> Drops = new();
        internal readonly HashSet<long> PickedStones = new();
        internal int StoneRevision { get; private set; }
        public RoomStatus Status { get; private set; }
        public WorkResult Result { get; private set; }
        public int Self { get; private set; }
        public byte SelfAvatar { get; private set; }
        internal PoseRequest SpawnPose { get; private set; }
        public bool InWorkshop { get; private set; }
        public bool Connecting { get; private set; }
        public string Code { get; private set; } = "";
        public string Error { get; private set; } = "";
        public event Action RoomChanged;
        public event Action<ProductionEntry[]> ProductionReceived;
        public readonly Dictionary<int, FacilityState> FacilityStates = new();
        private readonly Dictionary<int, FacilityState> lastFacilities = new();
        private readonly Dictionary<(int, ProductionCue), long> production = new();
        private float nextProduction;
        private readonly Dictionary<int, double> nextCrusherFeed = new(), nextIndustrialImpact = new();
        public event Action<LayoutPatch> LayoutChanged;
        public event Action<DroppedStone> DropChanged;
        public event Action<CrusherThrow> StoneThrown;

        public void Configure(RelayTransport settings)
        {
            relay = settings;
            transport = settings;
            autoCreatePlayer = false;
            maxConnections = 4;
            sendRate = 20;
        }

        internal void ClearError() => Error = "";

        private bool Commit()
        {
            if (simulation == null)
                return false;
            try
            {
                foreach (var player in participants.Values)
                    if (!player.Leaving)
                        RememberPlayer(player);
                if (saveSlot >= 0)
                    WorkshopSaves.WriteSlot(saveSlot, simulation.Snapshot());
                else
                    WorkshopSaves.Write(simulation.Snapshot());
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Error = "写入存档失败。请检查磁盘空间和目录权限。";
                Debug.LogError(ex.Message);
                return false;
            }
        }

        private void RememberPlayer(Participant player)
        {
            if (player.InventoryOwner != null)
                simulation.SavePlayerPosition(new FactorySave.PlayerPositionSave
                {
                    Owner = player.InventoryOwner, Position = player.Position, Yaw = player.Yaw,
                    Pitch = player.Pitch, Slot = player.Slot, Crouching = player.Crouching
                });
        }

        private void Welcome(NetworkConnectionToClient connection, Participant player)
        {
            if (simulation.TryPlayerPosition(player.InventoryOwner, out var saved))
            {
                if (PoseInside(saved.Position))
                    player.Position = saved.Position;
                player.Yaw = float.IsFinite(saved.Yaw) ? Mathf.Repeat(saved.Yaw, 360) : 0;
                player.Pitch = float.IsFinite(saved.Pitch) ? Mathf.Clamp(saved.Pitch, -87, 87) : 0;
                player.Slot = saved.Slot < FactorySimulation.SlotCount ? saved.Slot : (byte)0;
                player.Crouching = saved.Crouching;
                player.Motion = player.Crouching ? PlayerMotion.Crouch : PlayerMotion.Idle;
            }
            connection.Send(new RoomWelcome
            {
                Player = connection.connectionId, Avatar = player.Avatar,
                Pose = new PoseRequest { Position = player.Position, Yaw = player.Yaw, Pitch = player.Pitch,
                    Slot = player.Slot, Crouching = player.Crouching, Motion = player.Motion }
            });
        }

        private static async Task Authenticate()
        {
            if (string.IsNullOrWhiteSpace(Application.cloudProjectId))
                throw new InvalidOperationException("项目尚未绑定 Unity Cloud，暂时无法使用房间码。");
            if (UnityServices.State != ServicesInitializationState.Initialized)
                await UnityServices.InitializeAsync();
            if (!AuthenticationService.Instance.IsSignedIn)
                await AuthenticationService.Instance.SignInAnonymouslyAsync();
        }

        public void PlaySlot(int slot, bool overwrite, long newTotal = 0)
        {
            if (Connecting || isNetworkActive)
                return;
            BeginConnection(false);
            saveSlot = slot;
            try
            {
                FactorySave save = overwrite ? null : WorkshopSaves.ReadSlot(slot);
                if (save == null && Array.IndexOf(FactorySimulation.Sizes, newTotal) < 0)
                    throw new InvalidOperationException("请选择石头数量。");
                simulation = new FactorySimulation(save?.Mine.Total ?? newTotal, save);
                relay.SetupLocal(0);
                StartHost();
                if (save == null)
                    WorkshopSaves.WriteSlot(slot, simulation.Snapshot(), overwrite);
            }
            catch (Exception exception)
            {
                Error = exception.Message;
                simulation?.Dispose();
                simulation = null;
                if (isNetworkActive)
                    Leave();
                saveSlot = -1;
                Connecting = false;
            }
        }

        public async Task OpenMultiplayer()
        {
            if (!NetworkServer.active || !InWorkshop || Online || OpeningRelay)
                return;
            int generation = roomGeneration;
            openingRelay = true;
            Error = "";
            try
            {
                await Authenticate();
                var allocation = await RelayService.Instance.CreateAllocationAsync(maxConnections - 1);
                string code = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);
                if (generation != roomGeneration || !NetworkServer.active || !InWorkshop)
                    return;
                relay.OpenRelay(allocation.ToRelayServerData("dtls"));
                pendingCode = code;
                upgradingRelay = true;
                connectUntil = Time.unscaledTime + 15f;
            }
            catch (Exception exception)
            {
                if (generation == roomGeneration)
                    Error = exception.Message;
            }
            finally
            {
                if (generation == roomGeneration)
                    openingRelay = false;
            }
        }

        public async Task HostWorkshop(long size, bool online, ushort port = 7878)
        {
            if (Connecting || isNetworkActive)
                return;
            BeginConnection(online);
            try
            {
                var save = WorkshopSaves.Read(size);
                if (online)
                {
                    await Authenticate();
                    var allocation = await RelayService.Instance.CreateAllocationAsync(3);
                    pendingCode = await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId);
                    relay.SetupRelay(allocation.ToRelayServerData("dtls"));
                }
                else
                    relay.SetupLocal(port);

                simulation = new FactorySimulation(size, save);
                StartHost();
            }
            catch (Exception exception)
            {
                if (isNetworkActive)
                    Leave();
                simulation?.Dispose();
                simulation = null;
                Connecting = false;
                Error = exception.Message;
            }
        }

        public async Task JoinWorkshop(string code, bool online = true, ushort port = 7878)
        {
            if (Connecting || isNetworkActive)
                return;
            BeginConnection(online);
            try
            {
                if (online)
                {
                    if (string.IsNullOrWhiteSpace(code))
                        throw new ArgumentException("请输入房间码。");
                    await Authenticate();
                    pendingCode = code.Trim().ToUpperInvariant();
                    var allocation = await RelayService.Instance.JoinAllocationAsync(pendingCode);
                    relay.SetupRelay(allocation.ToRelayServerData("dtls"));
                }
                else
                    relay.SetupLocal(port);
                networkAddress = "127.0.0.1";
                StartClient();
            }
            catch (Exception exception)
            {
                if (isNetworkActive)
                    Leave();
                Connecting = false;
                Error = exception is RelayServiceException ? "无法加入房间。请核对房间码、房主状态和剩余名额。" : exception.Message;
            }
        }

        private void BeginConnection(bool online)
        {
            Connecting = true;
            requiresRelay = online;
            connectUntil = float.PositiveInfinity;
            Error = Code = pendingCode = "";
        }

        public void Leave()
        {
            closing = true;
            roomGeneration++;
            openingRelay = upgradingRelay = false;
            SimulationPaused = false;
            if (mode == NetworkManagerMode.Host)
                StopHost();
            else if (mode == NetworkManagerMode.ClientOnly)
                StopClient();
            ClearClient();
            closing = false;
            FinishQuit();
        }

        public override void Awake()
        {
            base.Awake();
            if (singleton == this)
                Application.wantsToQuit += WantsToQuit;
        }

        public override void OnDestroy()
        {
            Application.wantsToQuit -= WantsToQuit;
            base.OnDestroy();
        }

        private bool WantsToQuit()
        {
            if (mode != NetworkManagerMode.ClientOnly || !NetworkClient.ready || !InWorkshop)
                return true;
            quitAfterLeave = true;
            LeaveFrom(localPose);
            return false;
        }

        private void FinishQuit()
        {
            if (!quitAfterLeave)
                return;
            quitAfterLeave = false;
            Application.Quit();
        }

        internal void LeaveFrom(PoseRequest pose)
        {
            TrackLocalPose(pose);
            if (mode == NetworkManagerMode.ClientOnly && NetworkClient.ready && InWorkshop)
            {
                if (float.IsPositiveInfinity(leaveDeadline))
                {
                    leaveDeadline = Time.unscaledTime + 2f;
                    NetworkClient.Send(new PlayerLeaving { Pose = pose });
                }
                return;
            }
            Leave();
        }

        internal void TrackLocalPose(PoseRequest pose)
        {
            localPose = pose;
            if (mode == NetworkManagerMode.Host && participants.TryGetValue(0, out var host) && PoseInside(pose.Position))
            {
                ApplyPose(host, pose);
                host.Slot = pose.Slot;
            }
        }

        public override void OnStartServer()
        {
            serverPile = simulation.Quarry;
            simulation.StoneEjected += EjectStone;
            simulation.DeviceContentsDropped += DropDeviceContents;
            simulation.Produced += QueueProduction;
            simulation.HopperFed += ShowAutomaticHopperFeed;
            simulation.CrusherImpact += ShowCrusherImpact;
            NetworkServer.RegisterHandler<PoseRequest>(OnPose);
            NetworkServer.RegisterHandler<PlayerLeaving>((connection, request) =>
            {
                if (!participants.TryGetValue(connection.connectionId, out var player) || player.InventoryOwner == null || player.Leaving)
                    return;
                var pose = request.Pose;
                if (ValidLook(pose))
                    ApplyPose(player, pose, CanAcceptPosition(player, pose.Position));
                if (pose.Slot < FactorySimulation.SlotCount)
                    player.Slot = pose.Slot;
                if (!Commit())
                    return;
                player.Leaving = true;
                simulation.DetachEquipment(connection.connectionId);
                connection.Send(new PlayerLeaveAcknowledged());
            });
            NetworkServer.RegisterHandler<PlayerName>((connection, value) =>
            {
                if (participants.TryGetValue(connection.connectionId, out var player))
                {
                    string name = WorkshopPreferences.CleanName(value.Value);
                    if (name.Length > 0)
                        player.Name = name;
                }
            });
            NetworkServer.RegisterHandler<WorkRequest>(OnWork);
            NetworkServer.RegisterHandler<InventoryProfile>((connection, value) =>
            {
                if (!participants.TryGetValue(connection.connectionId, out var player) || player.InventoryOwner != null ||
                    !Guid.TryParseExact(value.Id, "N", out var key))
                    return;
                string owner = key.ToString("N");
                foreach (var other in participants.Values)
                    if (other.InventoryOwner == owner && !other.Leaving)
                    {
                        owner = Guid.NewGuid().ToString("N");
                        break;
                    }
                player.InventoryOwner = owner;
                simulation.AttachEquipment(connection.connectionId, owner);
                Welcome(connection, player);
                SyncInventory(connection, player, force: true);
                connection.Send(new RoomReady());
            });
            participants.Clear();
            serverDrops.Clear();
            serverPile.SetProgress(simulation.Mine.NextStone, simulation.PickedStones);
            foreach (var saved in new List<DroppedStone>(simulation.EquipmentDrops.Values))
            {
                var drop = saved;
                float rock = serverPile.SurfaceHeight(drop.Position, DropTraceRadius);
                if (rock > 0 && drop.Position.y < rock + DropTraceRadius)
                    drop.Position.y = rock + DropTraceRadius;
                drop.Origin = drop.Position;
                drop.StartedAt = NetworkTime.time;
                drop.FlightTime = 0;
                drop.PlayerDropped = false;
                serverDrops.Add(drop.Id, drop);
                simulation.EquipmentDrops[drop.Id] = drop;
            }
            sentLayouts.Clear();
            removed.Clear();
            activeDevices.Clear();
            previousRevision = simulation.LayoutRevision;
            previousDiscovery = simulation.Mine.Discovery;
            lastStatusTime = Time.unscaledTime;
            scansAtLastStatus = simulation.Mine.Scanned;
            foreach (int id in simulation.Devices)
                sentLayouts.Add(id, simulation.Layout(id));
            RefreshCrusherIntakes();
            nextTick = nextStatus = nextPose = nextBeltDropSync = Time.unscaledTime;
            nextSave = Time.unscaledTime + 60;
            connectUntil = Time.unscaledTime + 15;
        }

        public override void OnStartClient()
        {
            connectUntil = Time.unscaledTime + 15;
            NetworkClient.RegisterHandler<RoomWelcome>(value =>
            {
                Self = value.Player;
                SelfAvatar = value.Avatar;
                localPose = SpawnPose = value.Pose;
                sequence = 0;
                Result = default;
            });
            NetworkClient.RegisterHandler<RoomStatus>(value =>
            {
                if (value.NextStone != Status.NextStone)
                    PickedStones.RemoveWhere(id => id < value.NextStone);
                Status = value;
            });
            NetworkClient.RegisterHandler<StonePatch>(value =>
            {
                foreach (long id in value.Removed)
                    if (id >= Status.NextStone && PickedStones.Add(id))
                        StoneRevision++;
            });
            NetworkClient.RegisterHandler<UtilityPatch>(value =>
            {
                foreach (var state in value.States)
                    if (Layouts.ContainsKey(state.Id))
                        FacilityStates[state.Id] = state;
            });
            NetworkClient.RegisterHandler<ProductionPatch>(value => ProductionReceived?.Invoke(value.Entries));
            NetworkClient.RegisterHandler<LayoutPatch>(value =>
            {
                if (value.Remove)
                {
                    DeviceMotions.Remove(value.Device.Id);
                    FacilityStates.Remove(value.Device.Id);
                    LinkWaypoints.Remove(value.Device.Id);
                    Layouts.Remove(value.Device.Id);
                }
                else
                {
                    Layouts[value.Device.Id] = value.Device;
                    if (value.LinkWaypoints is { Length: > 0 })
                        LinkWaypoints[value.Device.Id] = value.LinkWaypoints;
                }
                LayoutChanged?.Invoke(value);
            });
            NetworkClient.RegisterHandler<DeviceMotion>(value =>
            {
                if (value.Progress.Length != 0)
                    DeviceMotions[value.Id] = value;
                else
                    DeviceMotions.Remove(value.Id);
            });
            NetworkClient.RegisterHandler<PlayerLeaveAcknowledged>(_ => Leave());
            NetworkClient.RegisterHandler<RoomProfileRequested>(request =>
            {
                const string key = "workshop.inventoryProfile";
                string owner = PlayerPrefs.GetString(key);
                if (!Guid.TryParseExact(owner, "N", out _))
                {
                    owner = Guid.NewGuid().ToString("N");
                    PlayerPrefs.SetString(key, owner);
                    PlayerPrefs.Save();
                }
                NetworkClient.Send(new InventoryProfile { Id = owner });
            });
            NetworkClient.RegisterHandler<RoomReady>(ready =>
            {
                if (requiresRelay && !NetworkServer.active)
                    Code = pendingCode;
                Connecting = requiresRelay && NetworkServer.active && string.IsNullOrEmpty(Code);
                InWorkshop = true;
                PublishName();
                RoomChanged?.Invoke();
            });
            NetworkClient.RegisterHandler<PlayerPose>(value => Players[value.Player] = value);
            NetworkClient.RegisterHandler<PlayerDeparture>(value => Players.Remove(value.Player));
            NetworkClient.RegisterHandler<WorkResult>(value => Result = value);
            NetworkClient.RegisterHandler<CrusherThrow>(value => StoneThrown?.Invoke(value));
            NetworkClient.RegisterHandler<DroppedStone>(value =>
            {
                if (value.Remove)
                    Drops.Remove(value.Id);
                else
                    Drops[value.Id] = value;
                DropChanged?.Invoke(value);
            });
        }

        public override void OnServerReady(NetworkConnectionToClient connection)
        {
            base.OnServerReady(connection);
            byte avatar = 0;
            if (connection.connectionId != 0)
            {
                int taken = 1;
                foreach (var entry in participants.Values)
                    taken |= 1 << entry.Avatar;
                for (avatar = 1; avatar < 4 && (taken & (1 << avatar)) != 0; avatar++) { }
                if (avatar == 4)
                {
                    connection.Disconnect();
                    return;
                }
            }
            Vector3 spawn = FactorySimulation.SpawnPoint + (avatar switch
            {
                1 => new Vector3(2.7f, 0, -.7f),
                2 => new Vector3(-2.7f, 0, -.7f),
                3 => new Vector3(0, 0, -2.7f),
                _ => Vector3.zero
            });
            if (!participants.TryAdd(connection.connectionId, new Participant
                { Position = spawn, LastMovement = Time.unscaledTime, Avatar = avatar, Name = WorkshopPreferences.RandomName() }))
                return;
            var participant = participants[connection.connectionId];
            if (connection.connectionId == 0)
            {
                participant.InventoryOwner = "host";
                simulation.AttachEquipment(connection.connectionId, participant.InventoryOwner);
                Welcome(connection, participant);
            }
            connection.Send(ReadStatus(0));
            const int stonesPerPacket = 64;
            var holes = new List<long>(stonesPerPacket);
            foreach (long stone in simulation.PickedStones)
            {
                holes.Add(stone);
                if (holes.Count == stonesPerPacket)
                {
                    connection.Send(new StonePatch { Removed = holes.ToArray() });
                    holes.Clear();
                }
            }
            if (holes.Count > 0)
                connection.Send(new StonePatch { Removed = holes.ToArray() });
            foreach (var layout in sentLayouts.Values)
                connection.Send(new LayoutPatch { Device = layout, LinkWaypoints = simulation.GetLinkWaypoints(layout.Id) });
            long tick = simulation.Mine.Tick;
            double time = NetworkTime.time;
            foreach (int id in activeDevices)
                connection.Send(new DeviceMotion { Id = id, At = time, Progress = simulation.DeviceProgress(id, tick) });
            foreach (var drop in serverDrops.Values)
                connection.Send(drop);
            SendFacilities(connection);
            if (participant.InventoryOwner != null)
            {
                SyncInventory(connection, participant, force: true);
                connection.Send(new RoomReady());
            }
            else
                connection.Send(new RoomProfileRequested());
        }

        public override void OnServerDisconnect(NetworkConnectionToClient connection)
        {
            if (connection != null && participants.Remove(connection.connectionId, out var player))
            {
                if (simulation != null && player.InventoryOwner != null && !player.Leaving)
                {
                    RememberPlayer(player);
                    simulation.DetachEquipment(connection.connectionId);
                    if (connection.connectionId != 0 && !closing)
                        Commit();
                }
                NetworkServer.SendToAll(new PlayerDeparture { Player = connection.connectionId }, sendToReadyOnly: true);
            }
            if (connection != null)
                base.OnServerDisconnect(connection);
        }

        public override void OnClientDisconnect()
        {
            if (!closing && string.IsNullOrEmpty(Error))
                Error = InWorkshop ? "已与房主断开连接。" : "连接失败。房间可能已满或已关闭。";
            ClearClient();
            FinishQuit();
        }

        public override void OnClientError(TransportError error, string reason)
        {
            Error = "房间网络错误。" + reason;
        }

        public override void OnStopServer()
        {
            Commit();
            saveSlot = -1;
            if (simulation != null)
            {
                simulation.StoneEjected -= EjectStone;
                simulation.DeviceContentsDropped -= DropDeviceContents;
                simulation.Produced -= QueueProduction;
                simulation.HopperFed -= ShowAutomaticHopperFeed;
                simulation.CrusherImpact -= ShowCrusherImpact;
            }
            simulation?.Dispose();
            simulation = null;
            serverPile = null;
            participants.Clear();
            foreach (var rock in groundBodies.Values)
                Destroy(rock.Body.gameObject);
            groundBodies.Clear();
            outletRocks.Clear();
            crusherIntakes.Clear();
            serverDrops.Clear();
            sentLayouts.Clear();
        }

        private void ClearClient()
        {
            leaveDeadline = float.PositiveInfinity;
            bool changed = InWorkshop;
            InWorkshop = Connecting = requiresRelay = false;
            Code = pendingCode = "";
            Layouts.Clear();
            LinkWaypoints.Clear();
            Players.Clear();
            Drops.Clear();
            DeviceMotions.Clear();
            PickedStones.Clear();
            StoneRevision = 0;
            Status = default;
            FacilityStates.Clear();
            lastFacilities.Clear();
            production.Clear();
            nextProduction = 0;
            nextCrusherFeed.Clear();
            nextIndustrialImpact.Clear();
            Result = default;
            if (changed)
                RoomChanged?.Invoke();
        }

        public void PublishName()
        {
            if (NetworkClient.ready)
                NetworkClient.Send(new PlayerName { Value = WorkshopPreferences.PlayerName });
        }

        public void SendPose(PoseRequest pose)
        {
            if (mode == NetworkManagerMode.ClientOnly && NetworkClient.ready && float.IsPositiveInfinity(leaveDeadline))
                NetworkClient.Send(pose, Channels.Unreliable);
        }

        public void Act(WorkRequest value, PoseRequest pose)
        {
            if (!NetworkClient.ready || !float.IsPositiveInfinity(leaveDeadline))
                return;
            if (mode == NetworkManagerMode.Host)
                TrackLocalPose(pose);
            else
                NetworkClient.Send(pose);
            value.Sequence = ++sequence;
            NetworkClient.Send(value);
        }

        private void OnPose(NetworkConnectionToClient connection, PoseRequest pose)
        {
            if (connection.connectionId != 0 && participants.TryGetValue(connection.connectionId, out var player) &&
                player.InventoryOwner != null && !player.Leaving && ValidLook(pose) && CanAcceptPosition(player, pose.Position))
                ApplyPose(player, pose);
        }

        private static bool ValidLook(PoseRequest pose) => float.IsFinite(pose.Yaw) && float.IsFinite(pose.Pitch);

        private static void ApplyPose(Participant player, PoseRequest pose, bool updatePosition = true)
        {
            if (updatePosition)
            {
                player.Position = pose.Position;
                player.LastMovement = Time.unscaledTime;
            }
            if (pose.Motion <= PlayerMotion.Crouch)
                player.Motion = pose.Motion;
            player.Yaw = Mathf.Repeat(pose.Yaw, 360);
            player.Pitch = Mathf.Clamp(pose.Pitch, -87, 87);
            player.Crouching = pose.Crouching;
        }

        private bool CanAcceptPosition(Participant player, Vector3 position)
        {
            float age = Mathf.Clamp(Time.unscaledTime - player.LastMovement, 0, 1);
            return PoseInside(position) && (position - player.Position).sqrMagnitude <=
                Mathf.Pow(2.5f + age * 7 * FactoryTechnology.Speed(simulation.Mine.Nodes), 2);
        }

        private bool PoseInside(Vector3 position) => float.IsFinite(position.x) && float.IsFinite(position.y) && float.IsFinite(position.z)
            && Mathf.Abs(position.x) <= serverPile.HalfWidth + 1 && position.y >= -.5f
            && position.y < serverPile.Layers * StonePile.Rise + 5
            && position.z >= -20 && position.z <= serverPile.Back + 1;

        private void OnWork(NetworkConnectionToClient connection, WorkRequest request)
        {
            int id = connection.connectionId;
            if (!participants.TryGetValue(id, out var player) || player.InventoryOwner == null || player.Leaving ||
                request.Sequence <= player.Sequence)
                return;
            if (request.Slot >= FactorySimulation.SlotCount)
                return;
            player.Sequence = request.Sequence;
            player.Slot = request.Slot;
            int slot = request.Slot;
            Vector3 position = player.Position + Vector3.up;
            bool Near(Vector3 point, float radius = 2.6f) => (position - point).sqrMagnitude <= radius * radius;
            bool NearCrusher(int crusher) => simulation.ContainsDevice(crusher) &&
                sentLayouts.TryGetValue(crusher, out var target) && FactorySimulation.IsCrusher(target.Kind) &&
                Near(target.Position + Vector3.up, 3.2f);
            string notice = request.Action switch
            {
                Work.Take when Near(FactorySimulation.TakePoint) => simulation.Take(id, slot),
                Work.Pick => PickStone(id, player, request),
                Work.PickDrop => PickDrop(id, player, request.Stone, slot),
                Work.Scan when Near(FactorySimulation.ScanPoint) => simulation.StartScan(id, slot),
                Work.Crush when NearCrusher(request.From) => ThrowIntoCrusher(id, player, request, slot),
                Work.Drop => DropItem(id, player, request),
                Work.SelectSlot => "",
                Work.Buy => BuyEquipment(id, player, request),
                Work.MoveItem => simulation.MoveItem(id, request.From, request.To, request.Item, request.Rotated),
                Work.SortBag => simulation.SortBag(id),
                Work.Build when Near(request.Position, 13) && (request.Device != Device.Belt || Near(request.End, 13)) =>
                    simulation.Build(serverPile, id, request.BuildSlot, request.Device, request.Position, request.End,
                        request.Yaw, request.Pitch, request.From, request.To),
                Work.Connect => simulation.Connect(id, request.BuildSlot, request.Device, request.From, request.To, request.End,
                    position, request.LinkWaypoints),
                Work.BuyNode => simulation.BuyNode(request.Level),
                Work.Dissolve when simulation.ContainsDevice(request.From) && Near(simulation.Layout(request.From).Position + Vector3.up, 3.2f) =>
                    simulation.InsertStone(id, slot, request.From),
                Work.Remove when sentLayouts.TryGetValue(request.From, out var removal) &&
                    WithinRemovalReach(removal, position, simulation.GetLinkWaypoints(removal.Id)) => simulation.UpdateDevice(request.From, request.Action),
                Work.Upgrade or Work.Toggle when sentLayouts.TryGetValue(request.From, out var layout) &&
                    Near(layout.Position, layout.Kind == Device.Belt ? 11 : 5) => simulation.UpdateDevice(request.From, request.Action),
                Work.Research => simulation.Research(request.Level),
                Work.Talent => simulation.Improve(request.Level),
                _ => "请靠近要操作的工位。"
            };
            if (request.Action is Work.BuyNode or Work.Research or Work.Talent)
                NetworkServer.SendToAll(ReadStatus(simulation.Throughput), sendToReadyOnly: true);
            SyncInventory(connection, player, notice, true);
        }

        private static bool WithinRemovalReach(DeviceLayout layout, Vector3 position, Vector3[] waypoints)
        {
            const float reach = 6.5f;
            foreach (var (start, end) in layout.Sections(waypoints))
            {
                Vector3 span = end - start;
                float fraction = Vector3.Dot(position - start, span) / Mathf.Max(.001f, span.sqrMagnitude);
                if ((position - (start + span * Mathf.Clamp01(fraction))).sqrMagnitude <= reach * reach)
                    return true;
            }
            return false;
        }

        private void SyncInventory(NetworkConnectionToClient connection, Participant player, string notice = "", bool force = false)
        {
            var slots = new string[FactorySimulation.SlotCount];
            var items = simulation.Inventory(connection.connectionId);
            bool changed = player.Slots == null;
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = simulation.HeldLabel(connection.connectionId, i);
                changed |= slots[i] != player.Slots?[i];
            }
            changed |= items.Length != player.Items?.Length;
            for (int i = 0; !changed && i < items.Length; i++)
                changed = items[i].Slot != player.Items[i].Slot || items[i].Kind != player.Items[i].Kind ||
                    items[i].Rotated != player.Items[i].Rotated;
            if (changed || force)
            {
                player.Slots = slots;
                player.Items = items;
                connection.Send(new WorkResult { Notice = notice, Slots = slots, Items = items });
            }
        }

        private static Vector3 PickOrigin(Participant player, WorkRequest request)
        {
            float standing = WorkshopAvatars.Height(player.Avatar);
            float eye = float.IsFinite(request.EyeHeight)
                ? Mathf.Clamp(request.EyeHeight, standing * .63f - .11f, standing - .11f)
                : standing - .11f;
            return player.Position + Vector3.up * eye;
        }

        private string ThrowIntoCrusher(int id, Participant player, WorkRequest request, int source)
        {
            string notice = simulation.Crush(id, source, out long stone, request.From);
            if (stone >= 0)
            {
                var crusher = sentLayouts[request.From];
                Vector3 target = crusher.Position + crusher.Rotation * Vector3.up;
                Vector3 eye = PickOrigin(player, request);
                Vector3 towardHopper = (target - eye).normalized;
                ShowCrusherFeed(crusher, eye - Vector3.up * .26f + towardHopper * .35f, stone);
            }
            return notice;
        }

        private void ShowCrusherFeed(DeviceLayout crusher, Vector3 origin, long stone) =>
            PublishCrusherEffect(crusher, new CrusherThrow
            {
                Origin = origin, Stone = stone, StartRotation = Quaternion.identity, Scale = .25f
            });

        private void ShowAutomaticHopperFeed(DeviceLayout hopper, DeviceLayout source, long stone)
        {
            if (source.Kind != Device.Belt)
            {
                ShowCrusherFeed(hopper, source.Output + Vector3.up * .10f, stone);
                return;
            }
            PublishCrusherEffect(hopper, new CrusherThrow
            {
                Origin = source.BeltStonePoint(1), StartRotation = source.BeltStoneRotation,
                Stone = stone, Scale = BeltRockScale, FromBelt = true
            });
        }

        private void ShowCrusherImpact(DeviceLayout crusher, long stone)
        {
            if (AllowCrusherVisual(crusher, nextIndustrialImpact))
                PublishCrusherEffect(crusher, new CrusherThrow { Origin = crusher.Position, Stone = stone, ImpactOnly = true });
        }

        private static bool AllowCrusherVisual(DeviceLayout crusher, Dictionary<int, double> next)
        {
            double now = NetworkTime.time;
            if (crusher.Kind != Device.IndustrialCrusher)
                return true;
            if (now < next.GetValueOrDefault(crusher.Id))
                return false;
            next[crusher.Id] = now + .35;
            return true;
        }

        private void PublishCrusherEffect(DeviceLayout crusher, CrusherThrow shot)
        {
            double now = NetworkTime.time;
            if (!shot.ImpactOnly)
            {
                if (now < nextCrusherFeed.GetValueOrDefault(crusher.Id))
                    return;
                nextCrusherFeed[crusher.Id] = now + CrusherFeedDuration;
            }
            shot.Target = crusher.Position + crusher.Rotation * Vector3.up;
            shot.StartedAt = now;
            NetworkServer.SendToAll(shot, sendToReadyOnly: true);
        }

        private bool DropPosition(Participant player, WorkRequest request, out DroppedStone drop)
        {
            serverPile.SetProgress(simulation.Mine.NextStone, simulation.PickedStones);
            Vector3 start = PickOrigin(player, request) - Vector3.up * .24f;
            Vector3 forward = Quaternion.Euler(0, player.Yaw, 0) * Vector3.forward;
            Vector3 end = start + forward * 1.15f;
            SweepDrop(serverPile, start, end, out float fraction);
            Vector3 origin = Vector3.Lerp(start, end, fraction);
            if (!LandDrop(serverPile, origin, out var landing))
            {
                origin = start;
                if (!LandDrop(serverPile, origin, out landing))
                {
                    drop = default;
                    return false;
                }
            }
            drop = new DroppedStone { Origin = origin, Position = landing, StartedAt = NetworkTime.time };
            return true;
        }

        private static bool LandDrop(StonePile quarry, Vector3 origin, out Vector3 landing)
        {
            landing = origin;
            float rock = quarry?.SurfaceHeight(origin, DropTraceRadius) ?? 0;
            if (rock > 0 && origin.y < rock + DropTraceRadius)
                return false;
            bool hasFloor = Physics.Raycast(origin, Vector3.down, out var floor, 100f,
                StonePile.SolidMask, QueryTriggerInteraction.Ignore);
            if (!hasFloor && rock <= 0)
                return false;
            float height = hasFloor ? floor.point.y : float.NegativeInfinity;
            if (rock > 0)
                height = Mathf.Max(height, rock);
            landing.y = Mathf.Min(origin.y, height + DropTraceRadius);
            return true;
        }

        private static bool SweepDrop(StonePile quarry, Vector3 start, Vector3 end, out float fraction)
        {
            Vector3 span = end - start;
            float length = span.magnitude;
            fraction = 1;
            if (length < .0001f)
                return false;
            bool hitSolid = Physics.SphereCast(start, DropTraceRadius, span / length, out var hit, length,
                StonePile.SolidMask, QueryTriggerInteraction.Ignore);
            if (hitSolid)
                fraction = Mathf.Clamp01((hit.distance - .012f) / length);
            if (quarry == null)
                return hitSolid;
            int steps = Mathf.Max(1, Mathf.CeilToInt(length * fraction / (StonePile.Cell * .5f)));
            float last = 0;
            for (int i = 0; i <= steps; i++)
            {
                float travel = fraction * i / steps;
                Vector3 point = start + span * travel;
                float rock = quarry.SurfaceHeight(point, DropTraceRadius);
                if (rock > 0 && point.y <= rock + DropTraceRadius)
                {
                    fraction = last;
                    return true;
                }
                last = travel;
            }
            return hitSolid;
        }

        internal static bool TraceThrow(StonePile quarry, Vector3 eye, Vector3 forward, float verticalAim, float charge,
            out DroppedStone drop)
        {
            const float step = .04f;
            verticalAim = Mathf.Clamp(verticalAim, -.999f, .999f);
            Vector3 aim = forward * Mathf.Sqrt(1 - verticalAim * verticalAim) + Vector3.up * verticalAim;
            Vector3 origin = eye + Quaternion.LookRotation(aim, Vector3.up) * ThrowOffset;
            drop = default;
            if (SweepDrop(quarry, eye, origin, out _) ||
                Physics.CheckSphere(origin, DropTraceRadius, StonePile.SolidMask, QueryTriggerInteraction.Ignore))
                return false;
            Vector3 velocity = aim * Mathf.Lerp(4.5f, 13f, charge) + Vector3.up * 2.5f;
            Vector3 previous = origin;
            for (int i = 1; i <= 150; i++)
            {
                float time = i * step;
                Vector3 next = DroppedStone.ProjectilePoint(origin, velocity, time);
                if (SweepDrop(quarry, previous, next, out float fraction))
                {
                    float flight = time - step + step * fraction;
                    Vector3 impact = DroppedStone.ProjectilePoint(origin, velocity, flight);
                    if (!LandDrop(quarry, impact, out var landing))
                    {
                        flight = time - step;
                        if (!LandDrop(quarry, previous, out landing))
                            return false;
                    }
                    drop = new DroppedStone { Origin = origin, Velocity = velocity, Position = landing, FlightTime = flight };
                    return true;
                }
                previous = next;
            }
            return false;
        }

        private void PublishDrop(DroppedStone drop)
        {
            if (drop.Item >= WorkshopItem.Arm)
            {
                drop.Id = simulation.NextEquipmentDrop--;
                simulation.EquipmentDrops.Add(drop.Id, drop);
            }
            serverDrops.Add(drop.Id, drop);
            NetworkServer.SendToAll(drop, sendToReadyOnly: true);
        }

        private void EjectStone(DeviceLayout outlet, StoneRange batch)
        {
            if (!outletRocks.TryGetValue(outlet.Id, out var rocks))
            {
                rocks = new List<long>();
                outletRocks.Add(outlet.Id, rocks);
            }
            if (rocks.Count >= RocksPerOutlet)
            {
                simulation.MergeGroundStones(rocks[0], rocks[1]);
                RemoveDrop(rocks[0]);
            }

            long id = simulation.NextEquipmentDrop--;
            simulation.StoreGroundStones(id, batch);
            rocks.Add(id);
            if (outlet.Kind == Device.Belt)
            {
                Vector3 tangent = (outlet.End - outlet.StraightStart).normalized;
                float speed = outlet.BeltLength * FactorySimulation.TickRate / FactorySimulation.TravelTicks(outlet);
                LaunchStone(id, outlet.Id, outlet.BeltStonePoint(1), tangent * speed, outlet.BeltStoneRotation);
                return;
            }

            Vector3 forward = outlet.OutputDirection;
            Vector3 side = Vector3.Cross(Vector3.up, forward);
            Vector3 origin = outlet.Output + Vector3.up * .14f +
                side * ((Mathf.Abs((int)(id % 5)) - 2) * .085f);
            LaunchStone(id, outlet.Id, origin, forward * 2.4f + Vector3.up * .55f);
        }

        private void DropDeviceContents(DeviceLayout layout, long id)
        {
            Vector3 origin = layout.Kind == Device.Belt ? layout.BeltPoint(.5f) : layout.Position + Vector3.up;
            LaunchStone(id, 0, origin + Vector3.up * .18f, Vector3.zero);
        }

        // The ore mesh extends slightly beyond one unit from its pivot.
        internal static float RockRadius(bool fromBelt) => (fromBelt ? BeltRockScale : GroundRockScale) + .001f;

        private Vector3 ClearStonePosition(Vector3 origin, float radius)
        {
            // Unity resolves later contacts, but a new body must start clear of the existing stones.
            float previousHeight;
            do
            {
                previousHeight = origin.y;
                foreach (var pair in groundBodies)
                {
                    Vector3 center = pair.Value.Body.position;
                    float separation = radius + RockRadius(serverDrops[pair.Key].FromBelt) + .002f;
                    if ((origin - center).sqrMagnitude < separation * separation)
                        origin.y = center.y + separation;
                }
            } while (origin.y > previousHeight);
            return origin;
        }

        private void LaunchStone(long id, int source, Vector3 origin, Vector3 velocity, Quaternion? beltRotation = null)
        {
            var rock = new GameObject("Ground stone collider");
            rock.transform.SetParent(transform, false);
            var rotation = beltRotation ?? Quaternion.Euler(id % 13L - 6, (id * 137L) % 360L, 0);
            float radius = RockRadius(beltRotation.HasValue);
            origin = ClearStonePosition(origin, radius);
            rock.transform.SetPositionAndRotation(origin, rotation);
            var sphere = rock.AddComponent<SphereCollider>();
            sphere.radius = radius;
            sphere.contactOffset = .002f;
            var body = rock.AddComponent<Rigidbody>();
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            body.linearDamping = .55f;
            body.angularDamping = 1.6f;
            body.linearVelocity = velocity;
            if (beltRotation.HasValue)
            {
                body.angularVelocity = Vector3.Cross(Vector3.up, velocity) / radius;
                body.maxAngularVelocity = body.angularVelocity.magnitude;
            }
            groundBodies.Add(id, (body, source));
            PublishDrop(new DroppedStone
            {
                Id = id, Item = WorkshopItem.Stone, Physical = true, Origin = origin, Position = origin,
                Rotation = rotation, StartedAt = NetworkTime.time, FromBelt = beltRotation.HasValue
            });
        }

        private void SyncGroundStones(bool factoryTick)
        {
            crushedDrops.Clear();
            foreach (var pair in groundBodies)
            {
                var body = pair.Value.Body;
                var drop = serverDrops[pair.Key];
                if (!factoryTick && drop.Settled)
                    continue;
                if (body.position.y < -3f)
                {
                    body.position = ClearStonePosition(new Vector3(drop.Origin.x, .5f, drop.Origin.z), RockRadius(drop.FromBelt));
                    body.linearVelocity = Vector3.zero;
                }
                if (factoryTick && CaptureInCrusher(pair.Key, body, drop.FromBelt))
                {
                    crushedDrops.Add(pair.Key);
                    continue;
                }
                bool settled = body.IsSleeping() ||
                    (body.linearVelocity.sqrMagnitude < .10f &&
                      Physics.Raycast(body.position, Vector3.down, RockRadius(drop.FromBelt) + .05f));
                if (drop.Settled == settled && (drop.Position - body.position).sqrMagnitude < .000025f &&
                    Quaternion.Angle(drop.Rotation, body.rotation) < 2f)
                    continue;
                drop.Settled = settled;
                drop.Position = body.position;
                drop.Rotation = body.rotation;
                serverDrops[pair.Key] = drop;
                NetworkServer.SendToAll(drop, sendToReadyOnly: true);
            }
            foreach (long id in crushedDrops)
                RemoveDrop(id);
        }

        private bool CaptureInCrusher(long id, Rigidbody body, bool fromBelt)
        {
            Vector3 position = body.position;
            foreach (DeviceLayout crusher in crusherIntakes)
            {
                Vector3 local = Quaternion.Inverse(crusher.Rotation) * (position - crusher.Position);
                if (local.y < .60f || local.y > 1.12f || local.x * local.x + local.z * local.z > .88f)
                    continue;
                if (Mathf.Abs(local.x) > .65f || Mathf.Abs(local.z) > .65f ||
                    !simulation.AcceptGroundStone(id, crusher.Id, out long stone, out bool empty))
                    continue;
                if (empty)
                    PublishCrusherEffect(crusher, new CrusherThrow
                    {
                        Origin = position, StartRotation = body.rotation,
                        Stone = stone, Scale = fromBelt ? BeltRockScale : GroundRockScale, InHopper = true
                    });
                return empty;
            }
            return false;
        }

        private void RefreshCrusherIntakes()
        {
            crusherIntakes.Clear();
            foreach (var layout in sentLayouts.Values)
                if (FactorySimulation.IsCrusher(layout.Kind))
                    crusherIntakes.Add(layout);
        }

        private void RemoveDrop(long id)
        {
            serverDrops.Remove(id);
            if (groundBodies.Remove(id, out var rock))
            {
                rock.Body.gameObject.SetActive(false);
                Destroy(rock.Body.gameObject);
                if (rock.Source != 0 && outletRocks.TryGetValue(rock.Source, out var rocks))
                {
                    rocks.Remove(id);
                    if (rocks.Count == 0)
                        outletRocks.Remove(rock.Source);
                }
            }
            if (NetworkServer.active)
                NetworkServer.SendToAll(new DroppedStone { Id = id, Remove = true }, sendToReadyOnly: true);
        }

        private string BuyEquipment(int id, Participant player, WorkRequest request)
        {
            bool canDrop = DropPosition(player, request, out var drop);
            string notice = simulation.Buy(id, request.Device, canDrop, out bool overflow);
            if (overflow)
            {
                drop.Item = FactorySimulation.ItemFor(request.Device);
                PublishDrop(drop);
            }
            return notice;
        }

        private string DropItem(int id, Participant player, WorkRequest request)
        {
            int source = request.Item == WorkshopItem.Empty ? request.Slot : request.From;
            WorkshopItem item = simulation.ItemAt(id, source);
            if (item == WorkshopItem.Empty || (request.Item != WorkshopItem.Empty && item != request.Item))
                return "当前物品格是空的。";
            bool charged = item != WorkshopItem.Stone && float.IsFinite(request.DropCharge) &&
                request.DropCharge > 0 && float.IsFinite(request.End.y);
            DroppedStone drop;
            if (charged)
            {
                serverPile.SetProgress(simulation.Mine.NextStone, simulation.PickedStones);
                Vector3 forward = Quaternion.Euler(0, player.Yaw, 0) * Vector3.forward;
                if (!TraceThrow(serverPile, PickOrigin(player, request), forward, request.End.y,
                    Mathf.Clamp01(request.DropCharge), out drop))
                    return "这里无法投掷。";
            }
            else if (!DropPosition(player, request, out drop))
                return "请靠近地面再丢弃。";
            drop.Item = item;
            drop.StartedAt = NetworkTime.time;
            drop.PlayerDropped = true;
            if (item == WorkshopItem.Stone)
            {
                if (!simulation.Drop(id, source, out long dropId))
                    return "当前物品格是空的。";
                LaunchStone(dropId, 0, drop.Origin, Vector3.zero);
                return "已丢下石头。";
            }
            if (!simulation.RemoveEquipment(id, source, item))
                return "当前物品格是空的。";
            PublishDrop(drop);
            return "已丢下设备。";
        }

        private void PickUpNearbyDrops()
        {
            pickupCandidates.Clear();
            double now = NetworkTime.time;
            foreach (var drop in serverDrops.Values)
                if (drop.Item >= WorkshopItem.Arm && drop.HasLanded(now) &&
                    (!drop.PlayerDropped || now - drop.StartedAt >= DropPickupDelay))
                    pickupCandidates.Add(drop.Id);
            if (pickupCandidates.Count == 0)
                return;

            foreach (var pair in participants)
            {
                int id = pair.Key;
                var player = pair.Value;
                if (player.InventoryOwner == null || player.Leaving || !NetworkServer.connections.TryGetValue(id, out var connection) ||
                    !connection.isReady)
                    continue;
                bool picked = false;
                float height = WorkshopAvatars.Height(player.Avatar) * (player.Motion == PlayerMotion.Crouch ? .63f : 1f);
                foreach (long dropId in pickupCandidates)
                {
                    if (!serverDrops.TryGetValue(dropId, out var drop) || !OverlapsPickup(player.Position, height, drop.Position))
                        continue;
                    picked |= CollectDrop(id, player.Slot, drop);
                }
                if (picked)
                    SyncInventory(connection, player, force: true);
            }
        }

        internal static float DropPickupDistance(Vector3 feet, Vector3 item) =>
            (item - (feet + Vector3.up * .65f)).sqrMagnitude;

        internal static bool DropVisible(Vector3 feet, float height, Vector3 item)
        {
            Vector3 body = feet + Vector3.up * Mathf.Clamp(item.y - feet.y, .23f, height);
            return !Physics.Linecast(body, item, 1 << WorkshopView.OccluderLayer, QueryTriggerInteraction.Ignore);
        }

        private string PickDrop(int client, Participant player, long id, int slot)
        {
            float height = WorkshopAvatars.Height(player.Avatar) * (player.Motion == PlayerMotion.Crouch ? .63f : 1f);
            if (!serverDrops.TryGetValue(id, out var drop) || !drop.HasLanded(NetworkTime.time) ||
                DropPickupDistance(player.Position, drop.Position) > ManualPickupReach * ManualPickupReach ||
                !DropVisible(player.Position, height, drop.Position))
                return "";

            return CollectDrop(client, slot, drop) ? "" : "背包已满。";
        }

        private bool CollectDrop(int client, int slot, DroppedStone drop)
        {
            if (drop.Item >= WorkshopItem.Arm)
            {
                if (!simulation.StoreEquipment(client, drop.Item))
                    return false;
                simulation.EquipmentDrops.Remove(drop.Id);
                RemoveDrop(drop.Id);
                return true;
            }

            if (!simulation.PickDropped(client, slot, drop.Id, out bool removed))
                return false;
            if (removed)
                RemoveDrop(drop.Id);
            return true;
        }

        private static bool OverlapsPickup(Vector3 feet, float height, Vector3 item)
        {
            Vector3 offset = item - feet;
            const float reach = .70f;
            if (Mathf.Abs(offset.x) > reach || Mathf.Abs(offset.z) > reach || offset.y < -.24f || offset.y > height + .24f)
                return false;
            return DropVisible(feet, height, item);
        }

        private string PickStone(int client, Participant player, WorkRequest request)
        {
            var mine = simulation.Mine;
            Vector3 origin = PickOrigin(player, request);
            float length = request.End.sqrMagnitude;
            if (!float.IsFinite(length) || length < .99f || length > 1.01f ||
                !serverPile.Pick(new Ray(origin, request.End.normalized), mine.NextStone, simulation.PickedStones, out long stone) ||
                stone != request.Stone)
                return "请靠近并瞄准一颗露出的石头。";

            string notice = simulation.Pick(client, stone, out bool removedStone, request.Slot);
            if (removedStone)
            {
                NetworkServer.SendToAll(ReadStatus(simulation.Throughput), sendToReadyOnly: true);
                if (stone >= simulation.Mine.NextStone)
                    NetworkServer.SendToAll(new StonePatch { Removed = new[] { stone } }, sendToReadyOnly: true);
            }
            return notice;
        }

        public override void Update()
        {
            base.Update();
            if (Time.unscaledTime >= leaveDeadline)
            {
                Leave();
                return;
            }
            if (Connecting && (Time.unscaledTime >= connectUntil || relay.AllocationLost))
            {
                Error = "连接房间超时或 Relay 分配已失效。";
                Leave();
                return;
            }
            if (!NetworkServer.active || simulation == null)
                return;
            if (upgradingRelay)
            {
                if (relay.IsBound)
                {
                    upgradingRelay = false;
                    requiresRelay = true;
                    Code = pendingCode;
                    GUIUtility.systemCopyBuffer = Code;
                }
                else if (relay.AllocationLost || Time.unscaledTime >= connectUntil)
                {
                    upgradingRelay = false;
                    relay.CloseRelay();
                    Error = "无法开放多人游戏。";
                }
            }
            if (requiresRelay && relay.AllocationLost)
            {
                Error = "Relay 已断开，工坊进度已保存。";
                Leave();
                return;
            }
            if (requiresRelay && Code.Length == 0 && relay.IsBound)
            {
                Code = pendingCode;
                Connecting = !InWorkshop;
            }

            float now = Time.unscaledTime;
            if (SimulationPaused && !Online)
            {
                nextTick = now + 1f / FactorySimulation.TickRate;
                return;
            }
            float interval = 1f / FactorySimulation.TickRate;
            bool advanced = now >= nextTick;
            if (now - nextTick > 1f)
                nextTick = now - 1f;
            while (now >= nextTick)
            {
                simulation.Tick();
                nextTick += interval;
            }
            if (previousRevision != simulation.LayoutRevision)
                SendLayoutChanges();

            var mine = simulation.Mine;
            if (now >= nextBeltDropSync || advanced)
            {
                SyncGroundStones(advanced);
                nextBeltDropSync = now + .04f;
            }
            if (advanced)
            {
                PickUpNearbyDrops();
                double time = NetworkTime.time - Mathf.Clamp(now - (nextTick - interval), 0, interval);
                foreach (int id in simulation.Devices)
                {
                    float[] progress = simulation.DeviceProgress(id, mine.Tick);
                    if (progress.Length != 0)
                        activeDevices.Add(id);
                    else if (!activeDevices.Remove(id))
                        continue;
                    NetworkServer.SendToAll(new DeviceMotion { Id = id, At = time, Progress = progress }, sendToReadyOnly: true);
                }
            }
            if (now >= nextProduction)
            {
                SendProduction();
                nextProduction = now + .2f;
            }
            if (mine.Discovery != previousDiscovery)
            {
                previousDiscovery = mine.Discovery;
                Commit();
                NetworkServer.SendToAll(ReadStatus(simulation.Throughput), sendToReadyOnly: true);
            }
            if (now >= nextStatus)
            {
                long rate = (long)((mine.Scanned - scansAtLastStatus) / Mathf.Max(.1f, now - lastStatusTime));
                lastStatusTime = now;
                scansAtLastStatus = mine.Scanned;
                NetworkServer.SendToAll(ReadStatus(rate), sendToReadyOnly: true);
                foreach (var pair in participants)
                    if (!pair.Value.Leaving && NetworkServer.connections.TryGetValue(pair.Key, out var connection))
                        SyncInventory(connection, pair.Value);
                SendFacilities(null);
                nextStatus = now + .5f;
            }
            if (now >= nextPose)
            {
                foreach (var pair in participants)
                {
                    var state = new PlayerPose
                    {
                        Player = pair.Key, Position = pair.Value.Position, Yaw = pair.Value.Yaw,
                        Motion = pair.Value.Motion, Name = pair.Value.Name,
                        Holding = !string.IsNullOrEmpty(pair.Value.Slots?[pair.Value.Slot]), Avatar = pair.Value.Avatar
                    };
                    NetworkServer.SendToAll(state, Channels.Unreliable, sendToReadyOnly: true);
                }
                nextPose = now + .08f;
            }
            if (now >= nextSave)
            {
                Commit();
                nextSave = now + 60;
            }
        }

        private void QueueProduction(int id, long amount, ProductionCue cue)
        {
            var key = (id, cue);
            production[key] = production.GetValueOrDefault(key) + amount;
        }

        private void SendProduction()
        {
            if (production.Count == 0)
                return;
            var entries = new List<ProductionEntry>(32);
            foreach (var pair in production)
            {
                entries.Add(new ProductionEntry { Id = pair.Key.Item1, Cue = pair.Key.Item2, Amount = pair.Value });
                if (entries.Count == 32)
                    Flush();
            }
            Flush();
            production.Clear();

            void Flush()
            {
                if (entries.Count == 0)
                    return;
                NetworkServer.SendToAll(new ProductionPatch { Entries = entries.ToArray() }, Channels.Unreliable, sendToReadyOnly: true);
                entries.Clear();
            }
        }

        private void SendFacilities(NetworkConnectionToClient connection)
        {
            var states = new List<FacilityState>(24);
            foreach (var pair in simulation.Facilities)
            {
                if (connection == null)
                {
                    if (lastFacilities.TryGetValue(pair.Key, out var previous) && SameFacility(previous, pair.Value))
                        continue;
                    lastFacilities[pair.Key] = pair.Value;
                }
                states.Add(pair.Value);
                if (states.Count == 24)
                    Flush();
            }
            Flush();

            void Flush()
            {
                if (states.Count == 0)
                    return;
                var message = new UtilityPatch { States = states.ToArray() };
                if (connection == null)
                    NetworkServer.SendToAll(message, sendToReadyOnly: true);
                else
                    connection.Send(message);
                states.Clear();
            }
        }

        private static bool SameFacility(FacilityState a, FacilityState b) =>
            a.Powered == b.Powered && a.Demand == b.Demand && a.Output == b.Output &&
            a.GridSupply == b.GridSupply && a.GridDemand == b.GridDemand && a.FluidIn == b.FluidIn && a.FluidOut == b.FluidOut;

        private RoomStatus ReadStatus(long rate)
        {
            var mine = simulation.Mine;
            return new RoomStatus
            {
                Total = mine.Total, Drawn = mine.Drawn, NextStone = mine.NextStone, Scanned = mine.Scanned, Crushed = mine.Crushed,
                Money = mine.Money, Rate = rate, Tech = mine.Tech, Talents = mine.Talents, Nodes = mine.Nodes,
                Discovery = mine.Discovery, TargetDestroyed = mine.TargetDestroyed,
                Blocked = simulation.Blocked, FirstBlocked = simulation.FirstBlocked
            };
        }

        private void SendLayoutChanges()
        {
            previousRevision = simulation.LayoutRevision;
            var live = simulation.Devices;
            removed.Clear();
            foreach (int id in sentLayouts.Keys)
                if (!simulation.ContainsDevice(id))
                    removed.Add(id);
            foreach (int id in removed)
            {
                NetworkServer.SendToAll(new LayoutPatch { Device = sentLayouts[id], Remove = true }, sendToReadyOnly: true);
                sentLayouts.Remove(id);
                lastFacilities.Remove(id);
                nextCrusherFeed.Remove(id);
                nextIndustrialImpact.Remove(id);
                activeDevices.Remove(id);
            }
            foreach (int id in live)
            {
                var layout = simulation.Layout(id);
                if (sentLayouts.TryGetValue(id, out var prior) && prior.Level == layout.Level &&
                    prior.Next == layout.Next && prior.Paused == layout.Paused &&
                    prior.Position == layout.Position && prior.End == layout.End &&
                    prior.JoinLength == layout.JoinLength && prior.JoinControl == layout.JoinControl && prior.JoinEnd == layout.JoinEnd)
                    continue;
                sentLayouts[id] = layout;
                NetworkServer.SendToAll(new LayoutPatch { Device = layout, LinkWaypoints = simulation.GetLinkWaypoints(id) }, sendToReadyOnly: true);
            }
            RefreshCrusherIntakes();
        }
    }
}

