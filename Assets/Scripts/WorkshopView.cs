using System.Collections;
using System.Collections.Generic;
using Mirror;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace Tomorin
{
    public sealed class WorkshopView : MonoBehaviour
    {
        internal const int OccluderLayer = 8;
        private const int SampleBudget = 96;
        private const float CrouchRatio = .63f;
        private const float JumpBuffer = .14f;
        private const float CoyoteTime = .11f;
        private const float DropHoldDelay = .3f;
        private const float DropFullCharge = 1.1f;
        private const float BeltRockSize = WorkshopNetwork.BeltRockScale;
        private const float PickRepeatInterval = .15f;
        private const float StoneDropInterval = .15f;
        private const float RemovalIndicatorDelay = .1f;
        private const float RemovalDuration = 1f;
        private const float BuildReach = 12.5f;
        private const float AimedPortReach = .65f;
        private const float EdgeSnapDistance = .55f;
        private const float ArmLinkLength = StonePile.FeederLinkLength;
        private static readonly Vector3 ArmDrop = new(0, 1.08f, 1);
        internal static readonly Key[] SlotKeys =
        {
            Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5,
            Key.Digit6, Key.Digit7, Key.Digit8, Key.Digit9
        };
        private static readonly int PreviewColor = Shader.PropertyToID("_BaseColor");
        private MaterialPropertyBlock previewTint;
        private readonly Dictionary<long, GameObject> droppedStones = new();
        private readonly List<(Transform Rock, DroppedStone Drop)> fallingStones = new();
        private readonly Dictionary<long, Transform> spinningItems = new();
        private sealed class Arm
        {
            public Transform Turret, Shoulder, Elbow, Claw, Left, Right, OutputArrow;
            public GameObject Stone;
            public Vector3 Pickup;
            public bool HasPickup;
            public float Previous;
        }

        private readonly Dictionary<int, Arm> arms = new();
        private readonly Dictionary<int, GameObject> hopperStones = new();
        private readonly Dictionary<int, GameObject> devices = new();
        private readonly Dictionary<int, DeviceLayout> presented = new();
        private sealed class Visitor
        {
            public GameObject Root, Model, Sample;
            public Text Nameplate;
            public Animator Animator;
        }

        private readonly Dictionary<int, Visitor> visitors = new();
        private readonly List<int> missing = new();
        private readonly Matrix4x4[] samples = new Matrix4x4[SampleBudget];
        private readonly Plane[] frustum = new Plane[6];
        private WorkshopApp app;
        private WorkshopCrosshair crosshair;
        private WorkshopNetwork room;
        private WorkshopStage stage;
        private StonePileView pile;
        private GameObject preview;
        private Renderer[] previewRenderers;
        private Transform previewArrow;
        private WorkshopBeltMesh previewBelt, previewBeltExit;
        private CharacterController controller;
        private Animator selfAnimator;
        private Camera eyes;
        internal Camera ViewCamera => eyes;
        internal int FocusedDevice { get; private set; }
        private readonly Dictionary<int, Transform> windRotors = new();
        private Transform heldItemAnchor;
        private GameObject heldItemModel;
        private WorkshopItem shownHeldItem;
        private Mesh stoneMesh, arrowMesh;
        private Material metal, dark, cream, ore, safety, cyan, ghost;
        private Material[] machines;
        private Material platformWood;
        private int climbingLadder, jumpedLadder;
        private float climbingSide;
        private float vertical, yaw, pitch, sendAt, buildYaw, buildHeight;
        private double motionTime;
        private float standingHeight, jumpUntil = -1, groundedUntil = -1;
        private float dropStartedAt = -1;
        private float nextStoneDropAt;
        private WorkshopItem chargingItem;
        private LineRenderer throwPreview;
        private Material throwMaterial;
        private float nextPickAt = -1;
        private bool crouching, runToggled, crouchToggled, sprintMode, crouchMode;
        private PlayerMotion motion;
        private int occupiedSlots;
        private int from;
        private int buildSlot;
        private Vector3 beginning;
        private Vector3 beltStartSide, beltStartSideAnchor;
        private int beltStartSideDevice;
        private readonly List<Vector3> linkWaypoints = new(FactorySimulation.MaxLinkWaypoints);
        private bool hasBeginning;
        private bool manualBuildDirection;
        private bool manualBeltSlope;
        private float buildPitch;
        private float? beltEndHeight;
        private Device? selection;
        private bool placementSuspended;
        private int landingLadder, landingEnd, landingSide;
        private DeviceLayout? lastValidPlacement;
        private Vector3 lastValidAim;

        public bool InputOpen { get; set; }
        public bool Building => selection.HasValue && !placementSuspended;
        public int SelectedSlot { get; private set; }
        public WorkshopItem SelectedItem => ItemAt(SelectedSlot);
        public bool HasInteractionTarget { get; private set; }
        public bool AimingAtCrusher { get; private set; }
        private int aimedCrusher;
        private int removalTarget;
        private float removalStartedAt;

        public void Initialize(WorkshopApp owner, WorkshopNetwork network, WorkshopStage workshop, WorkshopCrosshair reticle)
        {
            app = owner;
            crosshair = reticle;
            room = network;
            room.LayoutChanged += Apply;
            room.DropChanged += ShowDroppedStone;
            room.StoneThrown += ShowCrusherThrow;
            stage = workshop;
            metal = stage.Metal;
            dark = stage.Dark;
            cream = stage.Cream;
            ore = stage.Ore;
            safety = stage.Safety;
            cyan = stage.Cyan;
            ghost = new Material(stage.Ghost);
            ghost.SetFloat("_Surface", 1);
            ghost.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            ghost.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            ghost.SetFloat("_ZWrite", 0);
            ghost.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            ghost.renderQueue = (int)RenderQueue.Transparent;
            machines = new[] { safety, cyan, cream, metal, safety };
            platformWood = new Material(cream.shader) { name = "Wood Platform", color = new Color(.58f, .34f, .17f) };
            platformWood.SetFloat("_Smoothness", 0);
            stoneMesh = stage.StoneMesh;
            eyes = stage.ViewCamera;
            pile = new StonePileView(stage, room.PickedStones);
            var spawn = network.SpawnPose;
            yaw = spawn.Yaw;
            pitch = spawn.Pitch;
            SelectedSlot = spawn.Slot;
            crouching = spawn.Crouching;
            motion = spawn.Motion;
            crouchMode = WorkshopPreferences.ToggleCrouch;
            crouchToggled = crouching && crouchMode;
            transform.SetPositionAndRotation(spawn.Position, Quaternion.Euler(0, yaw, 0));
            controller = gameObject.AddComponent<CharacterController>();
            standingHeight = WorkshopAvatars.Height(network.SelfAvatar);
            controller.height = crouching ? standingHeight * CrouchRatio : standingHeight;
            controller.minMoveDistance = 0;
            controller.radius = .31f;
            controller.center = new Vector3(0, controller.height * .5f, 0);
            controller.stepOffset = .28f;
            var selfModel = stage.LoadAvatar(network.SelfAvatar, transform);
            if (selfModel != null)
            {
                selfAnimator = selfModel.GetComponent<Animator>();
                foreach (var renderer in selfModel.GetComponentsInChildren<Renderer>())
                    renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }
            eyes.transform.SetParent(transform, false);
            eyes.transform.localPosition = new Vector3(0, controller.height - .11f, 0);
            eyes.transform.localRotation = Quaternion.Euler(pitch, 0, 0);
            heldItemAnchor = new GameObject("First-person held item").transform;
            heldItemAnchor.SetParent(eyes.transform, false);
            heldItemAnchor.localPosition = WorkshopNetwork.HeldItemPosition;
            heldItemAnchor.localScale = Vector3.one * .46f;
            preview = new GameObject("Build preview");
            previewTint = new MaterialPropertyBlock();
            preview.SetActive(false);
            foreach (Vector3 well in FactorySimulation.OilWells)
            {
                var local = stage.transform.InverseTransformPoint(well);
                Cube("Oil well pad", stage.transform, local + Vector3.up * .015f, new Vector3(2.2f, .03f, 2.2f), dark, false);
                Cube("Oil well socket", stage.transform, local + Vector3.up * .045f, new Vector3(.6f, .06f, .6f), safety, false);
            }
            foreach (DeviceLayout device in room.Layouts.Values)
                Apply(new LayoutPatch { Device = device, LinkWaypoints = room.LinkWaypoints.GetValueOrDefault(device.Id) });
            foreach (var drop in room.Drops.Values)
                ShowDroppedStone(drop);
        }

        private static GameObject Cube(string label, Transform parent, Vector3 position, Vector3 size, Material material, bool collider = true)
        {
            var obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            obj.name = label;
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = position;
            obj.transform.localScale = size;
            obj.layer = OccluderLayer;
            var renderer = obj.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            if (!collider)
                obj.GetComponent<BoxCollider>().enabled = false;
            return obj;
        }

        private GameObject Rock(string label, Transform parent, Vector3 position, Vector3 size, Material material)
        {
            var obj = new GameObject(label, typeof(MeshFilter), typeof(MeshRenderer));
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = position;
            obj.transform.localScale = size;
            obj.GetComponent<MeshFilter>().sharedMesh = stoneMesh;
            var renderer = obj.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return obj;
        }

        private void ShowHeldItem()
        {
            WorkshopItem item = SelectedItem;
            if (shownHeldItem != item)
            {
                shownHeldItem = item;
                if (heldItemModel != null)
                {
                    heldItemModel.SetActive(false);
                    Destroy(heldItemModel);
                    heldItemModel = null;
                }
                Vector3 grip = new(0, .003f, .04f);
                if (item == WorkshopItem.Stone)
                {
                    heldItemModel = Rock("Held stone", heldItemAnchor, grip + Vector3.up * .064f, Vector3.one * .15f, ore);
                    heldItemModel.transform.localRotation = Quaternion.Euler(16, 22, 12);
                }
                else if (item >= WorkshopItem.Arm)
                {
                    Device kind = FactorySimulation.DeviceFor(item);
                    heldItemModel = new GameObject("Held " + Label(kind));
                    var model = heldItemModel.transform;
                    model.SetParent(heldItemAnchor, false);
                    model.localPosition = grip;
                    model.localRotation = Quaternion.Euler(9, -28, 0);
                    model.localScale = Vector3.one * (kind == Device.Feeder ? .08f : .10f);
                    BuildMachine(model, kind, false);
                }
            }
        }

        private void ShowDroppedStone(DroppedStone stone)
        {
            if (stone.Physical && droppedStones.ContainsKey(stone.Id))
                return;
            spinningItems.Remove(stone.Id);
            if (droppedStones.Remove(stone.Id, out var existing))
            {
                existing.SetActive(false);
                Destroy(existing);
            }
            if (stone.Remove)
                return;
            double now = NetworkTime.time;
            GameObject obj;
            if (stone.Item >= WorkshopItem.Arm)
            {
                obj = new GameObject("Dropped " + Label(FactorySimulation.DeviceFor(stone.Item)));
                obj.transform.position = stone.PositionAt(now);
                obj.transform.localScale = Vector3.one * .27f;
                var model = new GameObject("Miniature").transform;
                model.SetParent(obj.transform, false);
                model.localPosition = new Vector3(0, -.32f, 0);
                BuildMachine(model, FactorySimulation.DeviceFor(stone.Item), false);
                spinningItems.Add(stone.Id, obj.transform);
            }
            else
            {
                obj = Rock("Dropped stone", transform.parent, stone.PositionAt(now),
                    Vector3.one * (stone.FromBelt ? BeltRockSize : WorkshopNetwork.GroundRockScale), ore);
                obj.transform.rotation = stone.Physical ? stone.Rotation :
                    Quaternion.Euler(stone.Id % 13L - 6, (stone.Id * 137L) % 360L, 0);
            }
            droppedStones[stone.Id] = obj;
            if (!stone.Physical && !stone.HasLanded(now))
                fallingStones.Add((obj.transform, stone));
        }

        private void ShowCrusherThrow(CrusherThrow shot) => StartCoroutine(AnimateCrusherThrow(shot));

        private IEnumerator AnimateCrusherThrow(CrusherThrow shot)
        {
            const float fallTime = WorkshopNetwork.CrusherFeedDuration;
            const float chipTime = .44f;
            float elapsed = (float)(NetworkTime.time - shot.StartedAt);
            if (elapsed >= (shot.ImpactOnly ? chipTime : fallTime))
                yield break;

            var random = new System.Random(unchecked((int)shot.Stone * 16777619));
            var effect = new GameObject("Crusher impact");
            effect.transform.SetParent(stage.transform, false);
            Vector3 impact = shot.Target - Vector3.up * .21f;
            if (!shot.ImpactOnly)
            {
                Vector3 entry = shot.Target + Vector3.up * .25f;
                var rock = Rock("Falling sample", effect.transform, Vector3.zero, Vector3.one * shot.Scale, ore).transform;
                Vector3 tumble = new(210, 280 + (float)random.NextDouble() * 140, 130);
                bool directFeed = shot.FromBelt || shot.InHopper;
                while (elapsed < fallTime)
                {
                    float progress = Mathf.Clamp01(elapsed / fallTime);
                    const float entryProgress = .65f;
                    float approach = progress / entryProgress;
                    Vector3 rockPosition = directFeed ? Vector3.Lerp(shot.Origin, impact, progress) : progress < entryProgress
                        ? Vector3.Lerp(shot.Origin, entry, approach) + Vector3.up * (.33f * Mathf.Sin(approach * Mathf.PI))
                        : Vector3.Lerp(entry, impact, Mathf.InverseLerp(entryProgress, 1, progress));
                    if (shot.FromBelt)
                        rockPosition.y = Mathf.Lerp(shot.Origin.y, impact.y, progress * progress);
                    rock.position = rockPosition;
                    float roll = directFeed ? Mathf.SmoothStep(0, 1, progress) : progress;
                    rock.rotation = shot.StartRotation * Quaternion.Euler(tumble * roll);
                    yield return null;
                    elapsed = (float)(NetworkTime.time - shot.StartedAt);
                }
                Destroy(effect);
                yield break;
            }

            const int chipCount = 8;
            var chips = new (Transform Body, Vector3 Velocity, Vector3 Spin, float Size)[chipCount];
            for (int i = 0; i < chipCount; i++)
            {
                float angle = (i + (float)random.NextDouble() * .75f) * Mathf.PI * 2 / chipCount;
                Vector3 velocity = new(Mathf.Cos(angle) * .9f, 1.25f + (float)random.NextDouble() * .80f, Mathf.Sin(angle) * .9f);
                float size = .045f + (float)random.NextDouble() * .04f;
                Vector3 spin = new(380 * Mathf.Sin(angle), 420 * Mathf.Cos(angle), 620);
                var chip = Rock("Stone chip", effect.transform, Vector3.zero, Vector3.one * size, i % 2 == 0 ? ore : stage.WeatheredOre);
                chips[i] = (chip.transform, velocity, spin, size);
            }
            while (elapsed < chipTime)
            {
                float age = Mathf.Max(0, elapsed);
                foreach (var chip in chips)
                {
                    chip.Body.position = impact + chip.Velocity * (age + .018f) - Vector3.up * (4.9f * age * age);
                    chip.Body.rotation = Quaternion.Euler(chip.Spin * (age + .018f));
                    chip.Body.localScale = Vector3.one * (chip.Size * (1 - Mathf.InverseLerp(.18f, chipTime, age)));
                }
                yield return null;
                elapsed = (float)(NetworkTime.time - shot.StartedAt);
            }
            Destroy(effect);
        }

        private void Apply(LayoutPatch patch)
        {
            DeviceLayout value = patch.Device;
            if (presented.TryGetValue(value.Id, out var old) && !patch.Remove &&
                old.Level == value.Level && old.Paused == value.Paused &&
                old.Position == value.Position && old.End == value.End &&
                old.JoinLength == value.JoinLength && old.JoinControl == value.JoinControl && old.JoinEnd == value.JoinEnd)
            {
                presented[value.Id] = value;
                return;
            }
            if (devices.Remove(value.Id, out var existing))
            {
                existing.SetActive(false);
                Destroy(existing);
            }
            arms.Remove(value.Id);
            windRotors.Remove(value.Id);
            hopperStones.Remove(value.Id);
            if (patch.Remove)
            {
                presented.Remove(value.Id);
                return;
            }
            presented[value.Id] = value;
            var body = new GameObject($"Device {value.Id}");
            body.transform.position = value.Position;
            var target = body.AddComponent<WorkTarget>();
            target.Id = value.Id;
            if (FactorySimulation.IsLink(value.Kind))
            {
                foreach (var (start, end) in value.Sections(patch.LinkWaypoints))
                {
                    var span = Cube("Utility line", body.transform, Vector3.zero, Vector3.one,
                        value.Kind == Device.Wire ? cyan : safety);
                    Physics.IgnoreCollision(controller, span.GetComponent<Collider>());
                    SetSpan(span.transform, start, end, FactorySimulation.LinkThickness(value.Kind));
                }
            }
            else if (value.Kind == Device.Belt)
            {
                var belt = BuildBelt(body.transform, solid: true);
                belt.SetPath(value);
                PoseBeltArrow(BuildArrow(body.transform, "Belt direction"), value);
            }
            else
            {
                body.transform.rotation = value.Rotation;
                Arm arm = BuildMachine(body.transform, value.Kind, true);
                if (arm != null)
                    arms[value.Id] = arm;
                if (value.Kind == Device.Dissolver)
                {
                    GameObject stone = Rock("Processing stone", body.transform, Vector3.zero, Vector3.one * .15f, ore);
                    stone.SetActive(false);
                    hopperStones[value.Id] = stone;
                }
                if (value.Kind == Device.WindTurbine)
                    windRotors[value.Id] = body.transform.Find("Wind rotor");
                bool feeder = FactorySimulation.IsArm(value.Kind);
                if (value.Kind != Device.Crusher && FactorySimulation.CanUpgrade(value.Kind))
                {
                    for (int i = 0; i < value.Level; i++)
                        Cube("Tier indicator", body.transform, new Vector3((i - 1) * .22f, feeder ? .28f : 1.10f, feeder ? -.51f : -.48f),
                            new Vector3(.14f, .06f, feeder ? .20f : .26f), cream, false);
                }
                if (value.Paused)
                    Cube("Paused indicator", body.transform, new Vector3(feeder ? .52f : .64f, feeder ? .24f : 1.13f, .49f),
                        new Vector3(.18f, .12f, .18f), safety, false);
            }
            devices[value.Id] = body;
        }

        private static void SetSpan(Transform span, Vector3 start, Vector3 end, float thickness)
        {
            Vector3 delta = end - start;
            span.position = (start + end) * .5f;
            span.rotation = delta.sqrMagnitude > .00001f ? Quaternion.LookRotation(delta) : Quaternion.identity;
            span.localScale = new Vector3(thickness, thickness, Mathf.Max(.025f, delta.magnitude));
        }

        private void BuildLinkControls(Device kind, Keyboard key, Mouse mouse, Vector3 point, bool hasSurface,
            WorkTarget target, Ray buildRay, bool confirm)
        {
            if (key.xKey.wasPressedThisFrame)
            {
                CancelBuildPath();
                return;
            }
            if (mouse.rightButton.wasPressedThisFrame)
            {
                if (linkWaypoints.Count > 0)
                    linkWaypoints.RemoveAt(linkWaypoints.Count - 1);
                else if (!CancelBuildPath())
                    placementSuspended = true;
                preview.SetActive(false);
                return;
            }
            DeviceLayout source = presented.GetValueOrDefault(from);
            if (hasBeginning && !FactorySimulation.CanStartLink(kind, source, presented.Values))
                CancelBuildPath();
            DeviceLayout station = default;
            bool hit = target != null && presented.TryGetValue(target.Id, out station);
            if (!hasBeginning)
            {
                float depth = Vector3.Dot(point - buildRay.origin, buildRay.direction) + .20f;
                float nearest = .20f * .20f;
                foreach (var candidate in presented.Values)
                {
                    if (candidate.Kind != kind || candidate.LinkTo != 0)
                        continue;
                    float along = Vector3.Dot(candidate.End - buildRay.origin, buildRay.direction);
                    float distance = (candidate.End - buildRay.GetPoint(along)).sqrMagnitude;
                    if (along < 0 || along > depth || distance >= nearest ||
                        !FactorySimulation.CanStartLink(kind, candidate, presented.Values))
                        continue;
                    station = candidate;
                    nearest = distance;
                    hit = true;
                    point = candidate.End;
                }
            }
            bool oil = kind == Device.OilPipe;
            bool line = hit && FactorySimulation.IsLink(station.Kind);
            bool port = hit && (hasBeginning
                ? FactorySimulation.CanFinishLink(kind, FactorySimulation.LinkOrigin(kind, source, PresentedLayout),
                    station, presented.Values, PresentedLayout)
                : FactorySimulation.CanStartLink(kind, station, presented.Values) &&
                    (!line || (point - station.End).sqrMagnitude <= .55f * .55f));
            Vector3 aim = point;
            if (port)
                point = line ? station.End : FactorySimulation.Socket(station, oil, !hasBeginning);
            else if (hasBeginning && hasSurface)
                point.y += .12f;
            if (port && !InPlacementView(point))
            {
                port = false;
                point = aim;
            }
            if (hasBeginning && !port)
                point = KeepInPlacementView(point);
            Vector3 worker = transform.position + Vector3.up;
            bool valid = true, capped = false;
            Vector3 marker = !line && hit ? aim + (worker - aim).normalized * .12f : point;
            Vector3 visibleSpanStart = linkWaypoints.Count == 0 ? beginning : linkWaypoints[^1];
            Vector3 previous = hasBeginning ? beginning : marker;
            if (hasBeginning)
            {
                valid &= FactorySimulation.WithinLinkReach(worker, beginning);
                float length = 0;
                Vector3 last = beginning;
                foreach (Vector3 waypoint in linkWaypoints)
                {
                    valid &= FactorySimulation.WithinLinkReach(worker, waypoint);
                    length += Vector3.Distance(last, waypoint);
                    last = waypoint;
                }
                float nextLength = Vector3.Distance(last, point);
                float remaining = FactorySimulation.MaxLinkLength - length;
                if (nextLength > remaining + FactorySimulation.LinkLengthTolerance)
                {
                    point = Vector3.MoveTowards(last, point, remaining);
                    port = false;
                    capped = true;
                }
                else if (!port && !hit && remaining - nextLength < FactorySimulation.MinLinkSegmentLength)
                    capped = true;

                valid &= (point - last).sqrMagnitude >= FactorySimulation.MinLinkSegmentLength * FactorySimulation.MinLinkSegmentLength &&
                    (port || (capped || !hit && hasSurface && linkWaypoints.Count < FactorySimulation.MaxLinkWaypoints) &&
                        pile.Quarry != null && pile.Quarry.WithinBuildBounds(point));
            }
            else
                valid = port;
            valid &= FactorySimulation.WithinLinkReach(worker, point);
            Color regular = new(.45f, 1, .85f, .85f);
            for (int i = 0; i < previewRenderers.Length; i++)
            {
                Renderer segment = previewRenderers[i];
                if (i > linkWaypoints.Count)
                {
                    segment.gameObject.SetActive(false);
                    continue;
                }
                bool current = i == linkWaypoints.Count;
                Vector3 end = current ? hasBeginning ? point : marker : linkWaypoints[i];
                bool overlapping = hasBeginning && FactorySimulation.LinkSectionBlocked(pile.Quarry, presented.Values,
                    room == null ? null : LinkRoute, kind, previous, end, i == 0 ? from : 0,
                    current && port ? station.Id : 0);
                valid &= !overlapping;
                segment.gameObject.SetActive(true);
                SetSpan(segment.transform, previous, end, hasBeginning ? FactorySimulation.LinkThickness(kind) : .09f);
                previewTint.SetColor(PreviewColor, overlapping || current && !valid ? new Color(1, .44f, .32f, .8f) : regular);
                segment.SetPropertyBlock(previewTint);
                previous = end;
            }
            crosshair?.SetPlacementBlocked(hasBeginning && !valid);
            bool show = (hit || hasBeginning) && InPlacementView(hasBeginning ? point : marker);
            preview.SetActive(show);
            if (!confirm || !valid || !show ||
                !(hasBeginning ? PlacementSpanVisible(visibleSpanStart, point) : PlacementPointVisible(marker)))
                return;
            if (!hasBeginning)
            {
                from = station.Id;
                beginning = point;
                hasBeginning = true;
                return;
            }
            if (!port && !capped)
            {
                linkWaypoints.Add(point);
                return;
            }
            Act(new WorkRequest { Action = Work.Connect, Device = kind, From = from, To = port ? station.Id : 0,
                BuildSlot = buildSlot, End = point,
                LinkWaypoints = linkWaypoints.Count > 0 ? linkWaypoints.ToArray() : null });
            CancelBuildPath();
        }

        private DeviceLayout PresentedLayout(int id) => presented.GetValueOrDefault(id);

        private void BuildUtilityModel(Transform root, Device kind, bool solid)
        {
            if (FactorySimulation.IsLink(kind))
            {
                Cube("Utility segment", root, Vector3.up * .32f, new Vector3(.15f, .15f, 1.45f),
                    kind == Device.Wire ? cyan : safety, false);
                return;
            }
            Cube("Foundation", root, new Vector3(0, .14f, 0), new Vector3(1.5f, .28f, 1.5f), dark, solid);
            if (kind == Device.WindTurbine)
            {
                Cube("Mast", root, Vector3.up * 1.35f, new Vector3(.24f, 2.7f, .24f), metal, solid);
                var rotor = new GameObject("Wind rotor").transform;
                rotor.SetParent(root, false);
                rotor.localPosition = new Vector3(0, 2.64f, .30f);
                Cube("Hub", rotor, Vector3.zero, Vector3.one * .26f, cyan, false);
                for (int i = 0; i < 3; i++)
                {
                    var blade = Cube("Blade", rotor, Vector3.zero, new Vector3(.18f, 1.1f, .08f), cream, false).transform;
                    blade.localRotation = Quaternion.Euler(0, 0, i * 120);
                    blade.localPosition = blade.localRotation * Vector3.up * .65f;
                }
                return;
            }
            Cube("Housing", root, Vector3.up * .63f, new Vector3(1.26f, .78f, 1.35f),
                kind == Device.Refinery ? cream : metal, solid);
            Cube("Manifold", root, new Vector3(0, .44f, 0), new Vector3(.36f, .25f, 1.62f), safety, false);
            if (kind == Device.OilPump)
                Cube("Pump head", root, new Vector3(0, 1.22f, .08f), new Vector3(.31f, .39f, 1.4f), safety, false);
            else
            {
                int stacks = kind == Device.Refinery ? 2 : 1;
                for (int i = 0; i < stacks; i++)
                    Cube("Stack", root, new Vector3(i * .52f - .26f, 1.08f, .25f),
                        new Vector3(.32f, .72f, .32f), dark, false);
            }
        }

        private WorkshopBeltMesh BuildBelt(Transform root, bool solid)
        {
            var surface = new GameObject("Belt deck").AddComponent<WorkshopBeltMesh>();
            surface.transform.SetParent(root, false);
            surface.Initialize(dark, metal, solid);
            return surface;
        }

        private Transform BuildArrow(Transform root, string label)
        {
            if (arrowMesh == null)
            {
                arrowMesh = new Mesh { name = "Direction arrow" };
                arrowMesh.vertices = new Vector3[]
                {
                    new(-.035f, .035f, -.265f), new(-.035f, .035f, 0),
                    new(.035f, .035f, 0), new(.035f, .035f, -.265f),
                    new(-.15f, .035f, 0), new(0, .035f, .16f), new(.15f, .035f, 0)
                };
                arrowMesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6 };
                arrowMesh.RecalculateNormals();
            }
            var arrow = new GameObject(label).transform;
            arrow.SetParent(root, false);
            var marker = new GameObject("Arrow", typeof(MeshFilter), typeof(MeshRenderer));
            marker.transform.SetParent(arrow, false);
            marker.GetComponent<MeshFilter>().sharedMesh = arrowMesh;
            var renderer = marker.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = cyan;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return arrow;
        }

        private static void PoseBeltArrow(Transform arrow, DeviceLayout layout)
        {
            Vector3 direction = layout.End - layout.StraightStart;
            Vector3 center = layout.StraightStart + direction * .56f;
            arrow.SetPositionAndRotation(center, direction.sqrMagnitude > .00001f ?
                Quaternion.LookRotation(direction) : Quaternion.identity);
            arrow.localScale = Vector3.one * Mathf.Min(1, direction.magnitude / .55f);
        }

        private Arm BuildMachine(Transform root, Device kind, bool solid)
        {
            if (kind == Device.Ladder)
            {
                float height = DeviceLayout.LadderHeight;
                if (solid)
                {
                    var collider = root.gameObject.AddComponent<BoxCollider>();
                    root.gameObject.layer = OccluderLayer;
                    collider.center = Vector3.up * (height * .5f);
                    collider.size = new Vector3(DeviceLayout.BodySize(kind).x, height, DeviceLayout.LadderCollisionDepth);
                }
                for (int side = -1; side <= 1; side += 2)
                    Cube("Ladder rail", root, new Vector3(side * .48f, height * .5f, 0),
                        new Vector3(.12f, height, DeviceLayout.LadderCollisionDepth), metal, false);
                for (int rung = 1; rung <= 8; rung++)
                    Cube("Ladder rung", root, new Vector3(0, rung * .30f, 0), new Vector3(.9f, .065f, .12f), cream, false);
                return null;
            }
            if (kind == Device.WoodPlatform)
            {
                float thickness = DeviceLayout.PlatformThickness;
                Vector2 footprint = DeviceLayout.BodySize(kind);
                Vector3 center = Vector3.up * (thickness * .5f);
                Vector3 size = new(footprint.x, thickness, footprint.y);
                if (solid)
                {
                    var collider = root.gameObject.AddComponent<BoxCollider>();
                    root.gameObject.layer = OccluderLayer;
                    collider.center = center;
                    collider.size = size;
                }
                Cube("Wood Platform", root, center, size, platformWood, false);
                return null;
            }
            if (FactorySimulation.IsArm(kind))
            {
                var arm = BuildFeeder(root, solid);
                if (kind == Device.IndustrialArm)
                    Cube("Industrial housing", root, new Vector3(0, .24f, -.45f), new Vector3(.72f, .26f, .36f), cyan, false);
                return arm;
            }
            if (kind > Device.WoodPlatform && kind != Device.IndustrialScanner && kind != Device.IndustrialCrusher)
            {
                BuildUtilityModel(root, kind, solid);
                return null;
            }
            if (FactorySimulation.IsCrusher(kind) || kind == Device.Dissolver)
            {
                bool dissolver = kind == Device.Dissolver;
                BuildHopper(root, dissolver, solid);
                if (kind == Device.IndustrialCrusher)
                    Cube("Industrial housing", root, new Vector3(0, .24f, -.81f), new Vector3(1.18f, .29f, .09f), safety, false);
                if (dissolver || kind == Device.IndustrialCrusher)
                    Cube("Feed chute", root, new Vector3(0, .70f, -.835f), new Vector3(.67f, .08f, .32f), metal, false);
                return null;
            }
            if (kind == Device.Belt)
            {
                Cube("Miniature belt", root, new Vector3(0, .29f, 0), new Vector3(.87f, .24f, 1.55f), dark, solid);
                for (int roller = -2; roller <= 2; roller++)
                    Cube("Roller", root, new Vector3(0, .44f, roller * .28f), new Vector3(.78f, .13f, .13f), metal, false);
                return null;
            }
            Cube("Unit housing", root, new Vector3(0, .48f, 0), new Vector3(1.61f, .96f, 1.66f), dark, solid);
            Cube("Unit cover", root, new Vector3(0, .97f, 0), new Vector3(1.64f, .20f, 1.69f), kind == Device.IndustrialScanner ? cyan : machines[(int)kind], false);
            Cube("Input and output", root, new Vector3(0, .68f, 0), new Vector3(.78f, .16f, 2), metal, false);
            return null;
        }

        private Arm BuildFeeder(Transform root, bool solid)
        {
            Transform Joint(string name, Transform parent, Vector3 position)
            {
                var joint = new GameObject(name).transform;
                joint.SetParent(parent, false);
                joint.localPosition = position;
                return joint;
            }

            void Cylinder(string name, Transform parent, Vector3 position, float diameter, float height,
                Material material, bool axle = false)
            {
                GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                part.name = name;
                part.transform.SetParent(parent, false);
                part.transform.SetLocalPositionAndRotation(position, axle ? Quaternion.Euler(0, 0, 90) : Quaternion.identity);
                part.transform.localScale = new Vector3(diameter, height * .5f, diameter);
                part.layer = OccluderLayer;
                part.GetComponent<Collider>().enabled = false;
                var renderer = part.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }

            Cube("Anchor plate", root, new Vector3(0, .08f, 0), new Vector3(1.44f, .16f, 1.43f), dark, solid);
            Cube("Pedestal housing", root, new Vector3(0, .32f, 0), new Vector3(.76f, .48f, .78f), metal, solid);
            Cube("Indicator panel", root, new Vector3(0, .20f, -.51f), new Vector3(.77f, .12f, .29f), dark, false);
            Cylinder("Slew bearing", root, new Vector3(0, .60f, 0), .87f, .18f, dark);
            var turret = Joint("Turret", root, Vector3.up * StonePile.FeederShoulderHeight);
            Cylinder("Turret flange", turret, Vector3.down * .14f, .68f, .16f, safety);
            Cube("Shoulder yoke", turret, Vector3.down * .08f, new Vector3(.52f, .21f, .45f), dark, false);
            var shoulder = Joint("Shoulder", turret, Vector3.zero);
            var elbow = Joint("Elbow", shoulder, Vector3.forward * ArmLinkLength);
            var claw = Joint("Wrist", elbow, Vector3.forward * ArmLinkLength);

            Cylinder("Shoulder motor", shoulder, Vector3.zero, .61f, .64f, metal, true);
            Cylinder("Elbow motor", elbow, Vector3.zero, .43f, .52f, metal, true);
            Cube("Upper arm housing", shoulder, Vector3.forward * .62f, new Vector3(.36f, .32f, 1.08f), safety, false);
            Cube("Upper arm end", shoulder, Vector3.forward * 1.22f, new Vector3(.29f, .26f, .40f), safety, false);
            Cube("Forearm housing", elbow, Vector3.forward * .58f, new Vector3(.25f, .24f, .97f), cream, false);
            Cube("Forearm end", elbow, Vector3.forward * 1.16f, new Vector3(.20f, .20f, .49f), metal, false);
            for (int side = -1; side <= 1; side += 2)
            {
                Cylinder("Shoulder cap", shoulder, Vector3.right * (side * .34f), .38f, .06f, dark, true);
                Cylinder("Elbow cap", elbow, Vector3.right * (side * .28f), .26f, .06f, dark, true);
                Cube("Upper arm rib", shoulder, new Vector3(side * .185f, 0, .64f),
                    new Vector3(.027f, .09f, .77f), dark, false);
                for (int end = -1; end <= 1; end += 2)
                    Cylinder("Anchor bolt", root, new Vector3(side * .58f, .18f, end * .58f), .12f, .04f, metal);
            }

            Cylinder("Wrist bearing", claw, Vector3.zero, .26f, .19f, dark);
            Cube("Gripper carriage", claw, new Vector3(0, -.08f, 0), new Vector3(.42f, .13f, .28f), metal, false);
            Transform Jaw(int side)
            {
                var jaw = Joint(side < 0 ? "Left jaw" : "Right jaw", claw, Vector3.zero);
                Cube("Finger", jaw, new Vector3(0, -.18f, 0), new Vector3(.075f, .20f, .15f), metal, false);
                Cube("Grip pad", jaw, new Vector3(-side * .026f, -.26f, 0), new Vector3(.11f, .06f, .14f), dark, false);
                return jaw;
            }

            Cube("Discharge bracket", root, new Vector3(0, .46f, .57f), new Vector3(.40f, .45f, .31f), dark, false);
            Cube("Discharge tray", root, new Vector3(0, .70f, .72f), new Vector3(.65f, .10f, .55f), metal, false);
            for (int side = -1; side <= 1; side += 2)
                Cube("Tray rail", root, new Vector3(side * .30f, .78f, .72f), new Vector3(.055f, .08f, .51f), dark, false);
            var output = BuildArrow(root, "Discharge marking");
            output.localPosition = new Vector3(0, .723f, .77f);
            output.localScale = Vector3.one * .82f;

            GameObject stone = Rock("Gripped stone", claw, Vector3.down * StonePile.FeederGripOffset, Vector3.one * .13f, ore);
            var arm = new Arm
            {
                Turret = turret, Shoulder = shoulder, Elbow = elbow, Claw = claw, Left = Jaw(-1), Right = Jaw(1),
                OutputArrow = output, Stone = stone, Previous = -1
            };
            PoseArm(arm, 0, ArmDrop.z, ArmDrop.y, 0);
            return arm;
        }

        private void BuildHopper(Transform root, bool dissolver, bool solid)
        {
            Cube("Hopper base", root, new Vector3(0, .27f, 0), new Vector3(1.64f, .54f, 1.64f), dark, solid);
            Cube(dissolver ? "Slurry" : "Crusher intake", root, new Vector3(0, .58f, 0),
                new Vector3(1.32f, .07f, 1.32f), dissolver ? cyan : metal, solid);
            for (int side = -1; side <= 1; side += 2)
            {
                // Match the rim's outer depth so the wall ends clear the base faces.
                Cube("Hopper wall", root, new Vector3(side * .75f, .71f, 0), new Vector3(.17f, .40f, 1.67f), metal, solid);
                if (side > 0 || !dissolver)
                    Cube("Hopper rim", root, new Vector3(0, .71f, side * .75f), new Vector3(1.32f, .40f, .17f), safety, solid);
            }
            if (!dissolver)
                for (int roller = -2; roller <= 2; roller++)
                    Cube("Crusher rollers", root, new Vector3(0, .625f, roller * .24f), new Vector3(1.20f, .12f, .14f), dark, false);
        }

        internal WorkshopItem ItemAt(int slot)
        {
            if (room.Result.Items != null)
                foreach (var item in room.Result.Items)
                    if (item.Slot == slot)
                        return item.Kind;
            return WorkshopItem.Empty;
        }

        internal void BeginPlacement(InventoryItem item)
        {
            Device device = FactorySimulation.DeviceFor(item.Kind);
            placementSuspended = false;
            buildSlot = item.Slot;
            selection = device;
            buildYaw = yaw + 180;
            buildHeight = 0;
            buildPitch = 0;
            beltEndHeight = null;
            manualBeltSlope = false;
            hasBeginning = false;
            landingLadder = 0;
            lastValidPlacement = null;
            linkWaypoints.Clear();
            manualBuildDirection = false;
            preview.SetActive(false);
            Destroy(preview);
            preview = new GameObject("Build preview");
            if (device == Device.Belt)
            {
                previewBelt = BuildBelt(preview.transform, solid: false);
                previewBeltExit = BuildBelt(preview.transform, solid: false);
                previewArrow = BuildArrow(preview.transform, "Belt direction");
            }
            else if (FactorySimulation.IsLink(device))
            {
                previewArrow = null;
                for (int i = 0; i <= FactorySimulation.MaxLinkWaypoints; i++)
                    Cube("Utility preview", preview.transform, Vector3.zero, Vector3.one, ghost, false);
            }
            else
            {
                Arm arm = BuildMachine(preview.transform, device, false);
                previewArrow = arm?.OutputArrow;
                if (arm != null)
                    PoseArm(arm, 0, ArmDrop.z, ArmDrop.y, 0);
            }
            previewRenderers = preview.GetComponentsInChildren<Renderer>();
            foreach (var renderer in previewRenderers)
                renderer.sharedMaterial = ghost;
            preview.SetActive(false);
        }

        public void StopBuilding()
        {
            selection = null;
            placementSuspended = false;
            hasBeginning = false;
            landingLadder = 0;
            lastValidPlacement = null;
            crosshair?.SetPlacementBlocked(false);
            linkWaypoints.Clear();
            preview.SetActive(false);
        }

        internal bool CancelBuildPath()
        {
            if (!InputOpen || !hasBeginning)
                return false;
            hasBeginning = false;
            linkWaypoints.Clear();
            preview.SetActive(false);
            manualBuildDirection = false;
            manualBeltSlope = false;
            buildPitch = 0;
            beltEndHeight = null;
            return true;
        }

        private void Update()
        {
            if (room == null)
                return;
            double now = NetworkTime.time;
            float follow = 1 - Mathf.Exp(-22 * Time.unscaledDeltaTime);
            foreach (var drop in room.Drops.Values)
                if (drop.Physical && droppedStones.TryGetValue(drop.Id, out var rock))
                    rock.transform.SetPositionAndRotation(Vector3.Lerp(rock.transform.position, drop.Position, follow),
                        Quaternion.Slerp(rock.transform.rotation, drop.Rotation, follow));
            for (int i = fallingStones.Count - 1; i >= 0; i--)
            {
                var (rock, drop) = fallingStones[i];
                if (rock != null)
                    rock.position = drop.PositionAt(now);
                if (rock == null || drop.HasLanded(now))
                    fallingStones.RemoveAt(i);
            }
            foreach (var item in spinningItems)
            {
                var drop = room.Drops[item.Key];
                float phase = (drop.Id % 19L) * .71f;
                float hover = drop.HasLanded(now) ? .11f + .045f * Mathf.Sin((float)now * 2.2f + phase) : 0;
                item.Value.SetPositionAndRotation(drop.PositionAt(now) + Vector3.up * hover,
                    Quaternion.Euler(4 + drop.Id % 7L, (float)(now % 12) * 30 + (drop.Id * 137L) % 360L, 0));
            }
            var key = Keyboard.current;
            var mouse = Mouse.current;
            pile.Update(room.Status, room.StoneRevision);
            if (!room.SimulationPaused || room.Online)
                motionTime = now;
            AnimateMachines();
            if (Time.deltaTime > 0)
                MovePlayer(InputOpen ? key : null);
            if (selection.HasValue && ItemAt(buildSlot) != FactorySimulation.ItemFor(selection.Value))
                StopBuilding();
            if (InputOpen && key != null && mouse != null && !app.WorkshopPanelShortcutPressed)
                Control(key, mouse);
            else
            {
                crosshair?.SetPlacementBlocked(false);
                HasInteractionTarget = false;
                AimingAtCrusher = false;
                preview.SetActive(false);
                nextPickAt = -1;
                CancelRemoval();
                CancelDropCharge();
            }

            var pose = CurrentPose;
            room.TrackLocalPose(pose);
            if (Time.unscaledTime >= sendAt)
            {
                room.SendPose(pose);
                sendAt = Time.unscaledTime + .08f;
            }
            int count = 0;
            if (room.Result.Items != null)
                foreach (var item in room.Result.Items)
                    if (item.Kind == WorkshopItem.Stone)
                        count++;
            if (count != occupiedSlots)
            {
                app.PlayStoneSound(count < occupiedSlots);
                occupiedSlots = count;
            }
            stage.ShowProgress(room.Status);
            SyncVisitors();
        }

        private void MovePlayer(Keyboard key)
        {
            float dt = Time.deltaTime;
            float now = Time.time;
            bool wantsCrouch = crouching;
            bool running = false;
            if (key != null)
            {
                bool toggleSprint = WorkshopPreferences.ToggleSprint;
                bool toggleCrouch = WorkshopPreferences.ToggleCrouch;
                if (sprintMode != toggleSprint)
                    runToggled = false;
                if (crouchMode != toggleCrouch)
                    crouchToggled = false;
                sprintMode = toggleSprint;
                crouchMode = toggleCrouch;

                if (sprintMode && (key.leftShiftKey.wasPressedThisFrame || key.rightShiftKey.wasPressedThisFrame))
                    runToggled = !runToggled;
                if (crouchMode && key.cKey.wasPressedThisFrame)
                    crouchToggled = !crouchToggled;
                running = sprintMode ? runToggled : key.leftShiftKey.isPressed || key.rightShiftKey.isPressed;
                wantsCrouch = crouchMode ? crouchToggled : key.cKey.isPressed;
            }
            if (wantsCrouch || crouching && CanStand())
            {
                crouching = wantsCrouch;
                controller.height = crouching ? standingHeight * CrouchRatio : standingHeight;
                controller.center = Vector3.up * (controller.height * .5f);
            }

            if (controller.isGrounded && vertical <= 0)
            {
                groundedUntil = now + CoyoteTime;
                vertical = -2f;
            }
            else
            {
                bool holdingJump = key?.spaceKey.isPressed ?? false;
                float gravity = vertical < 0 ? 25f : holdingJump ? 16f : 40f;
                vertical = Mathf.Max(-24f, vertical - gravity * dt);
            }

            if (key == null || crouching)
                jumpUntil = -1;
            else if (key.spaceKey.wasPressedThisFrame)
                jumpUntil = now + JumpBuffer;

            if (now <= jumpUntil && (now <= groundedUntil || climbingLadder != 0))
            {
                jumpedLadder = climbingLadder;
                climbingLadder = 0;
                vertical = 5.1f * Mathf.Sqrt(FactoryTechnology.Height(room.Status.Nodes));
                jumpUntil = groundedUntil = -1;
            }

            Vector3 move = Vector3.zero;
            if (key != null)
            {
                float strafe = (key.dKey.isPressed ? 1 : 0) - (key.aKey.isPressed ? 1 : 0);
                float walk = (key.wKey.isPressed ? 1 : 0) - (key.sKey.isPressed ? 1 : 0);
                float moveSpeed = crouching ? 2.15f : running ? 6.1f : 4.15f;
                move = Vector3.ClampMagnitude(transform.right * strafe + transform.forward * walk, 1) * moveSpeed * (crouching ? 1f : FactoryTechnology.Speed(room.Status.Nodes));
            }

            int climb = key?.spaceKey.isPressed == true && climbingLadder == 0 ? 0 :
                (key?.wKey.isPressed == true ? 1 : 0) - (key?.sKey.isPressed == true ? 1 : 0);
            bool climbing = ApplyLadderMovement(climb, ref move);
            controller.stepOffset = controller.isGrounded && vertical < 0 ? crouching ? .16f : .28f : 0;
            if (vertical > 0 && jumpedLadder != 0 && presented.TryGetValue(jumpedLadder, out var ladder))
                move = ClearLadderDuringJump(ladder, move, dt);
            var collision = controller.Move((move + Vector3.up * vertical) * dt);
            if ((collision & CollisionFlags.Above) != 0 && vertical > 0)
                vertical = 0;
            if (jumpedLadder != 0 && (collision & CollisionFlags.Below) != 0 && vertical <= 0 &&
                key?.wKey.isPressed != true && key?.sKey.isPressed != true)
                jumpedLadder = 0;

            float speed = new Vector2(controller.velocity.x, controller.velocity.z).magnitude;
            motion = climbing ? PlayerMotion.Idle : !controller.isGrounded ? PlayerMotion.Jump
                : crouching ? PlayerMotion.Crouch
                : speed < .1f ? PlayerMotion.Idle
                : running ? PlayerMotion.Run : PlayerMotion.Walk;
            WorkshopAvatars.Animate(selfAnimator, motion, speed, dt);

            Vector3 eyeTarget = Vector3.up * (controller.height - .11f);
            eyes.transform.localPosition = Vector3.Lerp(eyes.transform.localPosition, eyeTarget, 1 - Mathf.Exp(-16 * dt));
        }

        private bool ApplyLadderMovement(int climb, ref Vector3 move)
        {
            if (jumpedLadder != 0)
            {
                climbingLadder = 0;
                return false;
            }
            if (climb == 0 && climbingLadder == 0)
                return false;

            foreach (var ladder in presented.Values)
            {
                if (ladder.Kind != Device.Ladder || climbingLadder != 0 && ladder.Id != climbingLadder)
                    continue;
                Quaternion rotation = ladder.Rotation;
                Vector3 axis = rotation * Vector3.up;
                if (axis.y <= .001f)
                    continue;
                Vector3 normal = rotation * Vector3.forward;
                Vector3 right = rotation * Vector3.right;
                Vector3 feet = transform.position - ladder.Position;
                float halfHeight = controller.height * .5f;
                float distance = Vector3.Dot(feet + Vector3.up * halfHeight, normal);
                float surfaceDistance = DeviceLayout.LadderCollisionDepth * .5f + controller.radius +
                    (halfHeight - controller.radius) * Mathf.Abs(normal.y);
                float top = DeviceLayout.LadderHeight * axis.y +
                    DeviceLayout.LadderCollisionDepth * .5f * Mathf.Abs(normal.y) + .06f;
                bool attached = climbingLadder == ladder.Id;
                float side = attached ? climbingSide : Mathf.Sign(distance);
                Vector3 face = Vector3.ProjectOnPlane(normal * side, Vector3.up).normalized;
                float approach = Vector3.Dot(move, face);
                if (Mathf.Abs(Vector3.Dot(feet, right)) > .56f || distance * side < .1f ||
                    distance * side > surfaceDistance + (attached ? .23f : .12f) ||
                    feet.y < -.30f || feet.y > top + .08f ||
                    !attached && approach >= -.25f || attached && approach > .45f ||
                    climb > 0 && feet.y >= top + .03f ||
                    climb < 0 && controller.isGrounded && feet.y <= .04f)
                    continue;
                climbingLadder = ladder.Id;
                climbingSide = side;
                if (climb > 0 && feet.y >= top - .10f)
                {
                    // Preserve the player's horizontal step over the ladder lip.
                    climbingLadder = 0;
                    vertical = Mathf.Max(vertical, 2.2f);
                    return false;
                }
                float rate = climb > 0 ? Mathf.Min(2.6f, (top - feet.y) / (axis.y * Time.deltaTime)) : climb * 2.6f;
                Vector3 climbVelocity = axis * rate + right * Mathf.Clamp(Vector3.Dot(move, right), -2.2f, 2.2f);
                vertical = climbVelocity.y;
                move = Vector3.ProjectOnPlane(climbVelocity, Vector3.up);
                jumpUntil = groundedUntil = -1;
                return true;
            }
            climbingLadder = 0;
            return false;
        }

        private Vector3 ClearLadderDuringJump(DeviceLayout ladder, Vector3 move, float dt)
        {
            Quaternion rotation = ladder.Rotation;
            Vector3 normal = rotation * Vector3.forward * climbingSide;
            if (normal.y >= 0)
                return move;

            Vector3 feet = transform.position - ladder.Position;
            float top = DeviceLayout.LadderHeight * (rotation * Vector3.up).y +
                DeviceLayout.LadderCollisionDepth * .5f * Mathf.Abs(normal.y);
            if (feet.y >= top ||
                Mathf.Abs(Vector3.Dot(feet, rotation * Vector3.right)) > DeviceLayout.BodySize(Device.Ladder).x * .5f + controller.radius)
                return move;

            float halfHeight = controller.height * .5f;
            float clearance = DeviceLayout.LadderCollisionDepth * .5f + controller.radius +
                (halfHeight - controller.radius) * Mathf.Abs(normal.y) + controller.skinWidth;
            float nextDistance = Vector3.Dot(feet + Vector3.up * (halfHeight + vertical * dt), normal);
            Vector3 away = Vector3.ProjectOnPlane(normal, Vector3.up);
            float horizontalLength = away.magnitude;
            if (nextDistance >= clearance || horizontalLength <= .001f)
                return move;

            // Clear the sloped face before the controller sweeps upward.
            away /= horizontalLength;
            float outwardSpeed = Vector3.Dot(move, away);
            controller.Move(away * Mathf.Max(outwardSpeed * dt, (clearance - nextDistance) / horizontalLength));
            return move - away * outwardSpeed;
        }

        private bool CanStand()
        {
            float radius = controller.radius - .03f;
            Vector3 top = transform.position + Vector3.up * (controller.height - radius);
            return !Physics.SphereCast(top, radius, Vector3.up, out _, standingHeight - controller.height + .03f,
                1 << OccluderLayer, QueryTriggerInteraction.Ignore);
        }

        private void Control(Keyboard key, Mouse mouse)
        {
            Vector2 look = mouse.delta.ReadValue() * (.115f * WorkshopApp.MouseSensitivity);
            yaw += look.x;
            pitch = Mathf.Clamp(pitch - look.y, -87, 87);
            transform.rotation = Quaternion.Euler(0, yaw, 0);
            eyes.transform.localRotation = Quaternion.Euler(pitch, 0, 0);

            for (int slot = 0; slot < SlotKeys.Length; slot++)
            {
                if (key[SlotKeys[slot]].wasPressedThisFrame)
                    SelectSlot(slot);
            }
            WorkshopItem selected = SelectedItem;
            if (!selection.HasValue && selected >= WorkshopItem.Arm)
                BeginPlacement(new InventoryItem { Slot = (byte)SelectedSlot, Kind = selected });

            bool dropping = key.qKey.isPressed || key.qKey.wasReleasedThisFrame;
            bool resumePlacement = placementSuspended && !dropping && mouse.leftButton.wasPressedThisFrame;
            if (resumePlacement)
                placementSuspended = false;

            Ray ray = new(eyes.transform.position, eyes.transform.forward);
            bool hitSomething = Physics.Raycast(ray, out var hit, Building ? BuildReach : 5f,
                1 << OccluderLayer, QueryTriggerInteraction.Ignore);
            var buildTarget = hitSomething ? hit.transform.GetComponentInParent<WorkTarget>() : null;
            var target = hit.distance <= 5f ? buildTarget : null;
            if (removalTarget != 0 && (!Application.isFocused || target == null ||
                target.Id != removalTarget || !presented.ContainsKey(removalTarget)))
                CancelRemoval();
            FocusedDevice = target != null ? target.Id : 0;
            aimedCrusher = 0;
            AimingAtCrusher = false;
            if (target != null && presented.TryGetValue(target.Id, out var aimed) && FactorySimulation.IsCrusher(aimed.Kind))
            {
                Vector3 worker = transform.position + Vector3.up;
                AimingAtCrusher = (worker - (aimed.Position + Vector3.up)).sqrMagnitude <= 3.2f * 3.2f;
                aimedCrusher = target.Id;
            }
            if (Application.isFocused)
                ControlDrop(key);
            else
                CancelDropCharge();
            if (!Application.isFocused || !key.eKey.isPressed)
                nextPickAt = -1;
            else if (key.eKey.wasPressedThisFrame)
                nextPickAt = Time.unscaledTime;
            HasInteractionTarget = false;
            crosshair?.SetPlacementBlocked(false);
            if (dropping)
                preview.SetActive(false);
            else if (Building)
            {
                bool onQuarry = pile.Raycast(ray, hitSomething ? hit.distance : BuildReach, out var quarryHit);
                var placementHit = onQuarry ? quarryHit : hit;
                var placementTarget = onQuarry ? null : buildTarget;
                bool hasSurface = onQuarry || hitSomething && (hit.normal.y >= .5f || buildTarget != null &&
                    (selection == Device.Belt || selection != Device.WoodPlatform && buildHeight > 0));
                Vector3 point = onQuarry || hitSomething ? placementHit.point : ray.GetPoint(BuildReach);
                BuildControls(key, mouse, point, placementHit.normal, hasSurface, placementTarget, ray,
                    onQuarry, !resumePlacement && mouse.leftButton.wasPressedThisFrame);
            }
            if (FindPickupDrop(ray, hitSomething ? hit.distance : float.PositiveInfinity) is long aimedDrop)
            {
                HasInteractionTarget = true;
                if (Application.isFocused && key.eKey.wasPressedThisFrame)
                {
                    Act(new WorkRequest { Action = Work.PickDrop, Stone = aimedDrop });
                    nextPickAt = -1;
                }
                return;
            }
            if (pile.Pick(ray, out long stone))
            {
                HasInteractionTarget = true;
                PickWhileHeld(new WorkRequest { Action = Work.Pick, Stone = stone, End = ray.direction });
                return;
            }
            if (Application.isFocused && key.eKey.wasPressedThisFrame && TryPickNearbyDrop())
            {
                nextPickAt = -1;
                return;
            }
            if (target != null)
            {
                if (target.Id == 0)
                {
                    Vector3 station = target.Action == Work.Take ? FactorySimulation.TakePoint : FactorySimulation.ScanPoint;
                    HasInteractionTarget = (transform.position + Vector3.up - station).sqrMagnitude <= 2.6f * 2.6f;
                    if (target.Action == Work.Take)
                        PickWhileHeld(new WorkRequest { Action = Work.Take });
                    else if (key.eKey.wasPressedThisFrame)
                        Act(new WorkRequest { Action = target.Action });
                }
                else if (presented.TryGetValue(target.Id, out var layout))
                {
                    HasInteractionTarget = true;
                    if (Application.isFocused)
                        ControlDeviceUse(key, layout);
                    if (key.uKey.wasPressedThisFrame)
                        Act(new WorkRequest { Action = Work.Upgrade, From = target.Id });
                    if (key.pKey.wasPressedThisFrame)
                        Act(new WorkRequest { Action = Work.Toggle, From = target.Id });
                }
            }
        }

        private bool TryPickNearbyDrop()
        {
            long? target = FindPickupDrop();
            if (!target.HasValue)
                return false;
            Act(new WorkRequest { Action = Work.PickDrop, Stone = target.Value });
            return true;
        }

        private long? FindPickupDrop(Ray? aim = null, float obstruction = 0)
        {
            double now = NetworkTime.time;
            float reachSquared = WorkshopNetwork.ManualPickupReach * WorkshopNetwork.ManualPickupReach;
            float nearest = aim.HasValue ? obstruction : reachSquared;
            long? target = null;
            Vector3 feet = transform.position;
            foreach (var drop in room.Drops.Values)
            {
                float distance = WorkshopNetwork.DropPickupDistance(feet, drop.Position);
                if (distance > reachSquared || !drop.HasLanded(now))
                    continue;
                if (aim is Ray ray)
                {
                    if (drop.Item != WorkshopItem.Stone)
                        continue;
                    Vector3 center = droppedStones.TryGetValue(drop.Id, out var rock)
                        ? rock.transform.position : drop.Position;
                    Vector3 offset = center - ray.origin;
                    float projected = Vector3.Dot(offset, ray.direction);
                    float radius = WorkshopNetwork.RockRadius(drop.FromBelt);
                    float inset = radius * radius - (offset - projected * ray.direction).sqrMagnitude;
                    if (projected <= 0 || inset < 0)
                        continue;
                    distance = Mathf.Max(0, projected - Mathf.Sqrt(inset));
                }
                if (distance > nearest ||
                    !WorkshopNetwork.DropVisible(feet, controller.height, drop.Position))
                    continue;
                nearest = distance;
                target = drop.Id;
            }
            return target;
        }

        private void ControlDeviceUse(Keyboard key, DeviceLayout layout)
        {
            if (key.eKey.wasPressedThisFrame)
            {
                CancelRemoval();
                removalTarget = layout.Id;
                removalStartedAt = Time.unscaledTime;
                nextPickAt = -1;
            }
            if (removalTarget != layout.Id)
                return;

            float elapsed = Time.unscaledTime - removalStartedAt;
            if (elapsed >= RemovalDuration)
            {
                CancelRemoval();
                Act(new WorkRequest { Action = Work.Remove, From = layout.Id });
            }
            else if (!key.eKey.isPressed)
            {
                CancelRemoval();
                if (!key.eKey.wasReleasedThisFrame)
                    return;
                if (FactorySimulation.IsCrusher(layout.Kind))
                    Act(new WorkRequest { Action = Work.Crush, From = layout.Id });
                else if (layout.Kind == Device.Dissolver)
                    Act(new WorkRequest { Action = Work.Dissolve, From = layout.Id });
                else if (FactorySimulation.IsArm(layout.Kind))
                    Act(new WorkRequest { Action = Work.Toggle, From = layout.Id });
            }
            else
                crosshair?.SetRemovalProgress(Mathf.InverseLerp(RemovalIndicatorDelay, RemovalDuration, elapsed));
        }

        private void CancelRemoval()
        {
            if (removalTarget == 0)
                return;
            removalTarget = 0;
            crosshair?.SetRemovalProgress(0);
        }

        private void PickWhileHeld(WorkRequest request)
        {
            float now = Time.unscaledTime;
            if (nextPickAt < 0 || now < nextPickAt)
                return;
            nextPickAt = now + PickRepeatInterval;
            Act(request);
        }

        private void ControlDrop(Keyboard key)
        {
            float now = Time.unscaledTime;
            if (key.qKey.wasPressedThisFrame && SelectedItem != WorkshopItem.Empty)
            {
                dropStartedAt = now;
                chargingItem = SelectedItem;
                nextStoneDropAt = now;
            }
            if (dropStartedAt < 0)
                return;
            if (chargingItem == WorkshopItem.Stone)
            {
                if (!key.qKey.isPressed && !key.qKey.wasPressedThisFrame)
                    CancelDropCharge();
                else if (now >= nextStoneDropAt)
                {
                    int slot = SelectedItem == WorkshopItem.Stone ? SelectedSlot : -1;
                    if (slot < 0 && room.Result.Items != null)
                    {
                        foreach (var item in room.Result.Items)
                            if (item.Kind == WorkshopItem.Stone)
                            {
                                slot = item.Slot;
                                break;
                            }
                    }
                    if (slot < 0)
                        CancelDropCharge();
                    else
                    {
                        nextStoneDropAt = now + StoneDropInterval;
                        Act(AimingAtCrusher && slot == SelectedSlot
                            ? new WorkRequest { Action = Work.Crush, From = aimedCrusher }
                            : new WorkRequest { Action = Work.Drop, From = slot, Item = WorkshopItem.Stone });
                    }
                }
                return;
            }
            if (SelectedItem != chargingItem)
            {
                CancelDropCharge();
                return;
            }
            float elapsed = now - dropStartedAt;
            float charge = elapsed < DropHoldDelay ? 0 :
                Mathf.Lerp(.15f, 1f, Mathf.InverseLerp(DropHoldDelay, DropFullCharge, elapsed));
            if (key.qKey.wasReleasedThisFrame)
            {
                Act(new WorkRequest { Action = Work.Drop, From = SelectedSlot, Item = chargingItem, DropCharge = charge,
                    End = eyes.transform.forward });
                CancelDropCharge();
            }
            else if (!key.qKey.isPressed)
                CancelDropCharge();
            else if (charge > 0)
                ShowThrowPreview(charge);
        }

        private void ShowThrowPreview(float charge)
        {
            if (!WorkshopNetwork.TraceThrow(pile.Quarry, eyes.transform.position, transform.forward,
                eyes.transform.forward.y, charge, out var path))
            {
                if (throwPreview != null)
                    throwPreview.enabled = false;
                return;
            }
            if (throwPreview == null)
            {
                var line = new GameObject("Throw trajectory");
                line.transform.SetParent(transform, false);
                throwPreview = line.AddComponent<LineRenderer>();
                throwMaterial = new Material(Resources.Load<Shader>("WorkshopThrowTrajectory"));
                throwPreview.sharedMaterial = throwMaterial;
                throwPreview.shadowCastingMode = ShadowCastingMode.Off;
                throwPreview.receiveShadows = false;
                throwPreview.widthMultiplier = .025f;
                throwPreview.useWorldSpace = true;
                throwPreview.textureMode = LineTextureMode.Tile;
            }
            const int samples = 32;
            Vector3 impact = DroppedStone.ProjectilePoint(path.Origin, path.Velocity, path.FlightTime);
            bool fallsAfterImpact = impact.y > path.Position.y + .01f;
            throwPreview.positionCount = fallsAfterImpact ? samples + 1 : samples;
            for (int i = 0; i < samples; i++)
                throwPreview.SetPosition(i, DroppedStone.ProjectilePoint(path.Origin, path.Velocity,
                    path.FlightTime * i / (samples - 1)));
            if (fallsAfterImpact)
                throwPreview.SetPosition(samples, path.Position);
            throwPreview.enabled = true;
        }

        private void CancelDropCharge()
        {
            dropStartedAt = -1;
            if (throwPreview != null)
                throwPreview.enabled = false;
        }

        private void BuildControls(Keyboard key, Mouse mouse, Vector3 point, Vector3 hitNormal, bool hasSurface,
            WorkTarget target, Ray buildRay, bool onQuarry, bool confirm)
        {
            Device kind = selection.Value;
            if (FactorySimulation.IsLink(kind))
            {
                BuildLinkControls(kind, key, mouse, point, hasSurface, target, buildRay, confirm);
                return;
            }
            bool belt = kind == Device.Belt;
            bool arm = FactorySimulation.IsArm(kind);
            bool woodPlatform = kind == Device.WoodPlatform;
            Vector3 aimedPoint = point;
            DeviceLayout aimedDevice = default;
            if (target != null)
                presented.TryGetValue(target.Id, out aimedDevice);
            bool woodEdge = woodPlatform && aimedDevice.Kind == Device.WoodPlatform;
            if (!hasSurface && !woodEdge)
                point.y = 0;
            if (key.xKey.wasPressedThisFrame)
                CancelBuildPath();
            if (belt && hasBeginning && from != 0 && (!presented.TryGetValue(from, out var origin) ||
                origin.Next != 0 || origin.Output != beginning))
                CancelBuildPath();
            if (mouse.rightButton.wasPressedThisFrame)
            {
                if (!CancelBuildPath())
                {
                    placementSuspended = true;
                    preview.SetActive(false);
                }
                return;
            }
            bool resetPlacement = mouse.middleButton.wasPressedThisFrame;
            if (resetPlacement)
            {
                buildYaw = yaw + 180;
                buildHeight = 0;
                buildPitch = 0;
                manualBuildDirection = false;
                manualBeltSlope = false;
                beltEndHeight = null;
            }
            float wheel = resetPlacement ? 0 : mouse.scroll.ReadValue().y;
            bool shift = key.shiftKey.isPressed;
            bool tiltWithWheel = key.altKey.isPressed;
            bool rotateWithWheel = wheel != 0 && shift && !tiltWithWheel;
            if (!resetPlacement && (rotateWithWheel || key.rKey.wasPressedThisFrame))
            {
                if (belt && hasBeginning && !manualBuildDirection)
                {
                    Vector3 heading = from != 0 && presented.TryGetValue(from, out var source)
                        ? source.OutputDirection : point - beginning;
                    buildYaw = Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg;
                }
                float turn = rotateWithWheel ? -Mathf.Sign(wheel) * 15 : (shift ? 15 : 90);
                buildYaw = Mathf.Repeat(buildYaw + turn, 360);
                manualBuildDirection = true;
            }
            if (resetPlacement || wheel != 0 || key.rKey.wasPressedThisFrame)
                lastValidPlacement = null;
            bool hasOilWell = kind != Device.OilPump;
            if (!hasOilWell && FactorySimulation.TryOilWell(point, out var well))
            {
                point = well;
                buildPitch = buildHeight = 0;
                hasSurface = true;
                hasOilWell = true;
            }
            float baseHeight = Mathf.Max(0, point.y);
            if (belt && aimedDevice.Id != 0 && !aimedDevice.IsStructure)
                baseHeight = 0;
            float surfaceHeight = baseHeight + (woodPlatform ? 0 : buildHeight) + (belt ? .72f : 0);
            Vector3 direction = Quaternion.Euler(0, buildYaw, 0) * Vector3.forward;
            bool fixedDirection = belt && hasBeginning && manualBuildDirection;
            if (fixedDirection)
            {
                float distance = Mathf.Max(0, Vector3.Dot(point - beginning, direction));
                Vector3 projected = beginning + direction * distance;
                point = new Vector3(projected.x, point.y, projected.z);
            }
            if (kind != Device.OilPump && wheel != 0 && tiltWithWheel)
            {
                float limit = belt ? 34.9f : DeviceLayout.MaxDevicePitch;
                buildPitch = Mathf.Clamp(buildPitch - Mathf.Sign(wheel) * 5, -limit, limit);
                manualBeltSlope = belt;
                beltEndHeight = null;
            }
            else if (kind != Device.OilPump && wheel != 0 && !rotateWithWheel)
            {
                float heightStep = Mathf.Sign(wheel) * .25f;
                if (belt && hasBeginning)
                {
                    Vector2 run = new(point.x - beginning.x, point.z - beginning.z);
                    float current = manualBeltSlope
                        ? Mathf.Clamp(beginning.y + run.magnitude * Mathf.Tan(-buildPitch * Mathf.Deg2Rad), .72f, 5)
                        : beltEndHeight ?? surfaceHeight;
                    beltEndHeight = Mathf.Clamp(current + heightStep, .72f, 5);
                    manualBeltSlope = false;
                    buildPitch = 0;
                }
                else
                {
                    buildHeight = Mathf.Clamp(buildHeight + heightStep, woodPlatform ? -4 : 0, 4);
                    if (!woodPlatform)
                        surfaceHeight = Mathf.Max(0, baseHeight + buildHeight + (belt ? .72f : 0));
                }
            }
            int linked = 0;
            float placementYaw = buildYaw, placementPitch = buildPitch;
            point.y = belt && hasBeginning ? beltEndHeight ?? surfaceHeight : surfaceHeight;
            bool blocked = !hasSurface || !hasOilWell;
            Vector3 beltStart = beginning, snappedSide = Vector3.zero;
            DeviceLayout beltPreview = default;
            bool showBlockedPlatform = false;
            if (belt)
            {
                float grade = Mathf.Tan(-buildPitch * Mathf.Deg2Rad);
                bool automaticHeight = buildHeight == 0 && beltEndHeight == null && !manualBeltSlope;
                if (hasBeginning && automaticHeight)
                    point.y = Mathf.Max(point.y, beginning.y);
                if (hasBeginning && manualBeltSlope)
                {
                    Vector2 run = new(point.x - beginning.x, point.z - beginning.z);
                    point.y = Mathf.Clamp(beginning.y + run.magnitude * grade, .72f, 5);
                }
                int nearAimedPort = 0;
                if (hasSurface && aimedDevice.Id != 0 && !fixedDirection)
                {
                    Vector3 port = hasBeginning ? aimedDevice.BeltIntake : aimedDevice.Output;
                    bool nearMouth = (port - aimedPoint).sqrMagnitude <= AimedPortReach * AimedPortReach ||
                        hasBeginning && aimedDevice.HasHopper &&
                        (aimedDevice.Input - aimedPoint).sqrMagnitude <= AimedPortReach * AimedPortReach;
                    if (nearMouth &&
                        (automaticHeight || aimedDevice.NearPortHeight(point, output: !hasBeginning)))
                        nearAimedPort = aimedDevice.Id;
                }
                DeviceLayout sender = hasBeginning ? PresentedLayout(from) : default;
                if (hasSurface)
                    linked = DeviceLayout.FindPort(presented.Values, point, output: !hasBeginning, aimed: nearAimedPort,
                        exclude: hasBeginning ? from : 0, eligible: hasBeginning ? CanSnapEnd : CanSnapStart);
                if (linked != 0)
                    point = hasBeginning ? presented[linked].BeltIntake : presented[linked].Output;
                else if (hasSurface && automaticHeight && !fixedDirection && aimedDevice.Id != 0 &&
                    aimedDevice.Kind != Device.Belt && !FactorySimulation.IsLink(aimedDevice.Kind) &&
                    !TrySnapBeltSide(aimedDevice, aimedPoint, hitNormal, ref point, ref direction, out snappedSide) &&
                    !aimedDevice.IsStructure && hitNormal.y >= .5f)
                    point.y = Mathf.Max(point.y, aimedDevice.TopHeight + .20f);
                if (hasBeginning && linked == 0)
                    point = beginning + Vector3.ClampMagnitude(point - beginning, DeviceLayout.MaxBeltLength);
                if (linked == 0 && (hasBeginning || hasSurface))
                    point = KeepInPlacementView(point);
                if (hasBeginning)
                {
                    beltStart = BeltStartFor(point);
                    if (linked == 0)
                        point = beltStart + Vector3.ClampMagnitude(point - beltStart, DeviceLayout.MaxBeltLength);
                }

                Vector3 startDirection = linked != 0 && !hasBeginning ? presented[linked].OutputDirection : direction;
                Vector3 marker = (startDirection + Vector3.up * grade) * DeviceLayout.MinBeltLength;
                var placement = new DeviceLayout
                {
                    Kind = Device.Belt, Position = hasBeginning ? beltStart : point,
                    End = hasBeginning ? point : point + marker
                };
                DeviceLayout exit = default;
                if (hasBeginning)
                {
                    blocked |= !DeviceLayout.ValidBelt(beltStart, point);
                    if (!blocked)
                        blocked = !ShapeBelt(ref placement, PresentedLayout(linked), out exit);
                    if ((point - beginning).sqrMagnitude < .015f)
                        placement.End = beltStart + (sender.Id == 0 ? marker :
                            sender.OutputDirection * DeviceLayout.MinBeltLength);
                }
                Vector3 worker = transform.position + Vector3.up;
                blocked |= (worker - placement.Position).sqrMagnitude > 169f || (worker - point).sqrMagnitude > 169f ||
                    BlocksPlacement(placement, hasBeginning ? from : linked, hasBeginning ? linked : 0);
                if (exit.JoinLength > 0)
                    blocked |= BlocksPlacement(exit, 0, exit.Next);
                previewBelt.SetPath(placement);
                beltPreview = placement;
                previewBeltExit.SetPath(exit, joinOnly: true);
                PoseBeltArrow(previewArrow, placement);

                bool CanSnapStart(DeviceLayout device) => InPlacementView(device.Output);

                bool CanSnapEnd(DeviceLayout receiver)
                {
                    if (!InPlacementView(receiver.BeltIntake))
                        return false;
                    Vector3 span = receiver.BeltIntake - beginning;
                    if (fixedDirection && (Vector3.Dot(span, direction) <= 0 ||
                        Mathf.Abs(Vector3.Cross(span, direction).y) > .12f))
                        return false;
                    for (int id = receiver.Id; from != 0 && id != 0; id = PresentedLayout(id).Next)
                        if (id == from)
                            return false;
                    var candidate = new DeviceLayout { Kind = Device.Belt, Position = BeltStartFor(receiver.BeltIntake), End = receiver.BeltIntake };
                    return DeviceLayout.ValidBelt(candidate.Position, candidate.End) &&
                        ShapeBelt(ref candidate, receiver, out var next) &&
                        !BlocksPlacement(candidate, from, receiver.Id) &&
                        (next.JoinLength == 0 || !BlocksPlacement(next, 0, next.Next));
                }

                bool ShapeBelt(ref DeviceLayout candidate, DeviceLayout receiver, out DeviceLayout next)
                {
                    next = default;
                    DeviceLayout upstream = sender;
                    if (upstream.Kind == Device.Belt && !DeviceLayout.JoinBelts(ref upstream, ref candidate) ||
                        sender.Id != 0 && !sender.BeltLeavesOutput(beginning, candidate.End))
                        return false;
                    if (receiver.Kind != Device.Belt)
                        return receiver.BeltEntersInput(candidate);
                    next = receiver;
                    return DeviceLayout.JoinBelts(ref candidate, ref next);
                }
            }
            else
            {
                var placement = new DeviceLayout { Kind = kind, Position = point, Yaw = buildYaw, Pitch = buildPitch };
                placement.Position.y += Mathf.Abs(Mathf.Sin(buildPitch * Mathf.Deg2Rad)) * DeviceLayout.PlacementHalfSize(kind).y;
                DeviceLayout unsnapped = placement;
                bool quarryPlatform = woodPlatform && (onQuarry || aimedDevice.Id == 0 &&
                    pile.Quarry?.PlacementBaseHeight(placement) > 0);
                bool freePlatform = woodPlatform && !blocked && CanPlaceMachine(placement, out _, out _);
                int aimedPlatform = woodEdge ? aimedDevice.Id : 0;
                bool platformSnap = woodPlatform &&
                    TryJoinWoodPlatform(ref placement, aimedPlatform, buildRay, aimedPoint, hasSurface);
                DeviceLayout landing = placement;
                bool ladderSnap = woodPlatform && !platformSnap &&
                    TrySnapLadderLanding(ref landing, aimedDevice, aimedPoint, hasSurface, buildRay) &&
                    (!freePlatform || Mathf.Abs(landing.Position.y - placement.Position.y) > .60f);
                if (ladderSnap)
                    placement = landing;
                bool snapped = ladderSnap || platformSnap;
                int aimedBelt = buildHeight == 0 && aimedDevice.Kind == Device.Belt ? aimedDevice.Id : 0;
                if (freePlatform || snapped || !quarryPlatform &&
                    ((!blocked || aimedBelt != 0) && TrySnapMachine(ref placement, aimedBelt, aimedPoint, hasSurface) ||
                        kind != Device.OilPump && TrySnapPlacementSurface(ref placement, aimedDevice, aimedPoint, hasSurface)))
                    blocked = false;
                else if (!blocked)
                    blocked = !CanPlaceMachine(placement, out _, out _);
                if ((blocked || !MachineInPlacementView(placement)) && hasSurface && kind != Device.OilPump)
                {
                    blocked = !TryCorrectMachinePlacement(ref placement, quarryPlatform);
                    if (blocked && !MachineInPlacementView(placement) && unsnapped.Position != placement.Position)
                    {
                        placement = unsnapped;
                        blocked = !TryCorrectMachinePlacement(ref placement, quarryPlatform);
                    }
                }
                // Adjust height after choosing the footprint and rotation.
                bool adjustedPlatform = woodPlatform && buildHeight != 0 && (hasSurface || snapped);
                if (adjustedPlatform)
                {
                    placement.Position.y = Mathf.Max(0, placement.Position.y + buildHeight);
                    if (quarryPlatform)
                    {
                        placement.Position.y = Mathf.Min(5f, placement.Position.y);
                        blocked = !TryCorrectMachinePlacement(ref placement, quarryPlatform, keepRequestedHeight: true) &&
                            !TryCorrectMachinePlacement(ref placement, quarryPlatform);
                    }
                    else
                        blocked = (placement.Position - transform.position).sqrMagnitude > 13f * 13f ||
                            !CanPlaceMachine(placement, out _, out _);
                }
                point = placement.Position;
                placementYaw = placement.Yaw;
                placementPitch = placement.Pitch;
                showBlockedPlatform = adjustedPlatform || quarryPlatform && hasSurface;
                if (!blocked && !woodPlatform)
                {
                    lastValidPlacement = placement;
                    lastValidAim = aimedPoint;
                }
                if (!blocked || arm || showBlockedPlatform)
                    preview.transform.SetPositionAndRotation(point, placement.Rotation);
            }
            crosshair?.SetPlacementBlocked(blocked);
            bool showLast = blocked && !belt && !arm && kind != Device.WoodPlatform && lastValidPlacement is DeviceLayout last &&
                (lastValidAim - aimedPoint).sqrMagnitude <= .55f * .55f &&
                CanPlaceMachine(last, out _, out _);
            bool showBlocked = arm && (hasSurface || aimedDevice.Id != 0) || belt && (hasSurface || hasBeginning) ||
                showBlockedPlatform;
            Vector3 focus = showLast ? lastValidPlacement.Value.Position : point;
            bool show = (!blocked || showLast || showBlocked) && InPlacementView(belt ? focus : focus + Vector3.up * .09f);
            preview.SetActive(show);
            if (!show)
                return;
            if (showLast && lastValidPlacement is DeviceLayout previous)
                preview.transform.SetPositionAndRotation(previous.Position, previous.Rotation);
            foreach (var renderer in previewRenderers)
            {
                Color color = blocked ? new Color(.95f, .35f, .25f, .42f) : renderer.transform.parent == previewArrow
                    ? new Color(.81f, 1, .96f, .96f) : new Color(.24f, .86f, .83f, .4f);
                previewTint.SetColor(PreviewColor, color);
                renderer.SetPropertyBlock(previewTint);
            }
            if (blocked || !confirm || !(belt ? PlacementBeltVisible(beltPreview) : PlacementModelVisible()))
                return;
            if (kind == Device.Belt && !hasBeginning)
            {
                beginning = point;
                beltStartSide = snappedSide;
                beltStartSideDevice = snappedSide == Vector3.zero ? 0 : aimedDevice.Id;
                beltStartSideAnchor = point - snappedSide * (DeviceLayout.BeltHalfWidth *
                    Mathf.Abs(Vector3.Dot(Vector3.Cross(Vector3.up, direction).normalized, snappedSide)));
                beltEndHeight = null;
                from = linked;
                hasBeginning = true;
                return;
            }

            Act(new WorkRequest
            {
                Action = Work.Build, Device = kind, Yaw = placementYaw, Pitch = belt ? 0 : placementPitch, BuildSlot = buildSlot,
                Position = belt ? beltStart : point, End = point,
                From = kind == Device.Belt ? from : 0, To = linked
            });
            if (belt)
            {
                manualBuildDirection = false;
                manualBeltSlope = false;
                buildPitch = 0;
            }
            hasBeginning = false;
        }

        private bool TrySnapBeltSide(DeviceLayout device, Vector3 aim, Vector3 hitNormal,
            ref Vector3 point, ref Vector3 direction, out Vector3 snappedSide)
        {
            snappedSide = Vector3.zero;
            Quaternion rotation = device.Rotation, inverse = Quaternion.Inverse(rotation);
            Vector3 local = inverse * (aim - device.Position);
            Vector3 normal = inverse * hitNormal;
            Vector2 half = DeviceLayout.BodySize(device.Kind) * .5f;
            bool sideHit = Mathf.Abs(normal.y) < .55f;
            float edgeX = half.x - Mathf.Abs(local.x), edgeZ = half.y - Mathf.Abs(local.z);
            if (!sideHit && Mathf.Min(edgeX, edgeZ) > EdgeSnapDistance)
                return false;

            bool alongX = sideHit ? Mathf.Abs(normal.x) > Mathf.Abs(normal.z) : edgeX < edgeZ;
            float sign = Mathf.Sign(alongX ? local.x : local.z);
            Vector3 face = alongX ? Vector3.right : Vector3.forward;
            Vector3 outward = Vector3.ProjectOnPlane(rotation * (face * sign), Vector3.up).normalized;
            if (outward == Vector3.zero)
                return false;

            float extent = alongX ? half.x : half.y;
            if (alongX)
                local.x = sign * Mathf.Max(extent, Mathf.Abs(local.x));
            else
                local.z = sign * Mathf.Max(extent, Mathf.Abs(local.z));
            Vector3 edge = device.Position + rotation * local;
            edge.y = Mathf.Max(.72f, aim.y);
            Vector3 span = hasBeginning ? edge - beginning : manualBuildDirection ? direction : outward;
            if (hasBeginning && Vector3.Dot(span, outward) >= -.025f)
                return false;
            Vector3 beltSide = Vector3.Cross(Vector3.up, span).normalized;
            point = edge + outward * (.035f + DeviceLayout.BeltHalfWidth * Mathf.Abs(Vector3.Dot(beltSide, outward)));
            if (!hasBeginning && !manualBuildDirection)
                direction = outward;
            if (!hasBeginning)
                snappedSide = outward;
            return true;
        }

        private Vector3 BeltStartFor(Vector3 end)
        {
            if (from != 0 || beltStartSide == Vector3.zero)
                return beginning;
            // Turning the belt increases the width projected onto the face it started beside.
            Vector3 lateral = Vector3.Cross(Vector3.up, end - beltStartSideAnchor).normalized;
            float clearance = DeviceLayout.BeltHalfWidth * Mathf.Abs(Vector3.Dot(lateral, beltStartSide));
            Vector3 start = beltStartSideAnchor + beltStartSide * clearance;
            if (Vector3.Dot(end - beltStartSideAnchor, beltStartSide) >= 0 &&
                presented.TryGetValue(beltStartSideDevice, out var device))
            {
                var belt = new DeviceLayout { Kind = Device.Belt };
                // The first part of a nearly parallel belt can still graze the face as it approaches the endpoint.
                for (int i = 0; i < 8 && belt.OverlapsSection(start, end, device); i++)
                    start += beltStartSide * .06f;
            }
            return start;
        }

        private bool PlacementBeltVisible(DeviceLayout path)
        {
            for (int i = 0; i <= 8; i++)
                if (PlacementPointVisible(path.BeltPoint(i / 8f) + Vector3.up * .06f))
                    return true;
            return false;
        }

        private bool PlacementSpanVisible(Vector3 start, Vector3 end)
        {
            for (int i = 0; i <= 8; i++)
                if (PlacementPointVisible(Vector3.Lerp(start, end, i / 8f)))
                    return true;
            return false;
        }

        private bool PlacementModelVisible()
        {
            foreach (var renderer in previewRenderers)
                if (renderer.enabled && renderer.gameObject.activeInHierarchy && (PlacementPointVisible(renderer.bounds.center) ||
                    PlacementPointVisible(renderer.bounds.ClosestPoint(eyes.transform.position))))
                    return true;
            return false;
        }

        private bool PlacementPointVisible(Vector3 point)
        {
            if (!InPlacementView(point))
                return false;
            Vector3 offset = point - eyes.transform.position;
            float distance = offset.magnitude - .045f;
            var ray = new Ray(eyes.transform.position, offset);
            return !Physics.Raycast(ray, distance, 1 << OccluderLayer, QueryTriggerInteraction.Ignore) &&
                !pile.Raycast(ray, distance, out _);
        }

        private bool InPlacementView(Vector3 point)
        {
            Vector3 viewport = eyes.WorldToViewportPoint(point);
            return viewport.z >= eyes.nearClipPlane && viewport.z <= eyes.farClipPlane &&
                viewport.x >= 0 && viewport.x <= 1 && viewport.y >= 0 && viewport.y <= 1;
        }

        private Vector3 KeepInPlacementView(Vector3 point)
        {
            Vector3 viewport = eyes.WorldToViewportPoint(point);
            if (InPlacementView(point))
                return point;
            viewport.z = Mathf.Clamp(viewport.z, eyes.nearClipPlane + .08f, BuildReach);
            viewport.x = Mathf.Clamp(viewport.x, .035f, .965f);
            viewport.y = Mathf.Clamp(viewport.y, .035f, .965f);
            return eyes.ViewportToWorldPoint(viewport);
        }

        private bool MachineInPlacementView(DeviceLayout placement) =>
            InPlacementView(placement.Position + Vector3.up * .09f);

        private bool TryCorrectMachinePlacement(ref DeviceLayout placement, bool quarryPlatform, bool keepRequestedHeight = false)
        {
            DeviceLayout candidate = placement;
            int maxRing = quarryPlatform ? 6 : 2;
            Vector3 reachOrigin = quarryPlatform ? transform.position : transform.position + Vector3.up;
            for (int ring = 0; ring <= maxRing; ring++)
                for (int side = 0; side < (ring == 0 ? 1 : 8); side++)
                {
                    Vector3 offset = Quaternion.Euler(0, side * 45, 0) * (Vector3.forward * (.24f * ring));
                    candidate.Position = placement.Position + offset;
                    if (!keepRequestedHeight && candidate.Kind == Device.WoodPlatform && pile.Quarry != null)
                    {
                        float support = pile.Quarry.PlacementBaseHeight(candidate);
                        if (quarryPlatform && ring > 0)
                            candidate.Position.y = support + (support > 0 ? .025f : 0);
                        else if (support > candidate.Position.y)
                            candidate.Position.y = support + .025f;
                    }
                    if (MachineInPlacementView(candidate) &&
                        (candidate.Position - reachOrigin).sqrMagnitude <= 13f * 13f &&
                        CanPlaceMachine(candidate, out _, out _) &&
                        (!quarryPlatform || PlacementPointVisible(candidate.Position +
                            candidate.Rotation * (Vector3.up * (DeviceLayout.PlatformThickness * .5f)))))
                    {
                        placement = candidate;
                        return true;
                    }
                }
            return false;
        }

        private bool TryJoinWoodPlatform(ref DeviceLayout placement, int aimed, Ray ray, Vector3 aim, bool hasSurface)
        {
            return DeviceLayout.SnapWoodPlatform(presented.Values, aimed, ref placement, ray,
                Vector3.Distance(ray.origin, aim), hasSurface,
                option => (option.Position - transform.position).sqrMagnitude <= 13f * 13f &&
                    MachineInPlacementView(option) && CanPlaceMachine(option, out _, out _));
        }

        private bool TrySnapLadderLanding(ref DeviceLayout placement, DeviceLayout aimed, Vector3 aim, bool hasSurface, Ray ray)
        {
            if (placement.Pitch != 0)
                return false;
            DeviceLayout original = placement, snapped = placement;
            float nearest = float.PositiveInfinity;
            float aimDistance = Vector3.Distance(ray.origin, aim);
            int bestLadder = 0, bestEnd = 0, bestSide = 0;
            foreach (var ladder in presented.Values)
            {
                if (ladder.Kind != Device.Ladder)
                    continue;
                bool direct = ladder.Id == aimed.Id;
                if (!direct && aimed.Kind == Device.Ladder)
                    continue;
                Vector3 axis = ladder.Rotation * Vector3.up;
                Quaternion yawRotation = Quaternion.Euler(0, ladder.Yaw, 0);
                Vector3 forward = yawRotation * Vector3.forward;
                Vector3 right = yawRotation * Vector3.right;
                float axisAlongRay = Vector3.Dot(axis, ray.direction);
                Vector3 fromLadder = ray.origin - ladder.Position;
                float perpendicular = 1 - axisAlongRay * axisAlongRay;
                float aimedHeight = direct || perpendicular < .001f
                    ? Vector3.Dot(aim - ladder.Position, axis)
                    : (Vector3.Dot(fromLadder, axis) -
                        Vector3.Dot(fromLadder, ray.direction) * axisAlongRay) / perpendicular;
                bool atMiddle = aimedHeight > .25f && aimedHeight < DeviceLayout.LadderHeight - .25f;
                for (int end = 0; end < 3; end++)
                {
                    bool middle = end == 2;
                    if (middle && !atMiddle)
                        continue;
                    float along = middle ? aimedHeight : end * DeviceLayout.LadderHeight;
                    Vector3 endpoint = ladder.Position + axis * along;
                    float edgeHeight = endpoint.y + (end == 1 ? ladder.SideExtent(Vector3.up) : 0);
                    bool directSnap = direct && (middle || (aim - endpoint).sqrMagnitude <= 1.15f * 1.15f);
                    Vector3 railEdge = endpoint + right * Mathf.Clamp(Vector3.Dot(aim - endpoint, right), -.54f, .54f);
                    float edgeDistance = Vector3.Dot(railEdge - ray.origin, ray.direction);
                    Vector3 closest = ray.GetPoint(edgeDistance);
                    bool nearRay = edgeDistance > .05f && edgeDistance <= Mathf.Min(BuildReach, aimDistance + .07f) &&
                        (closest - railEdge).sqrMagnitude <= .65f * .65f;
                    bool nearSurface = hasSurface && Mathf.Abs(aim.y - edgeHeight) <= .60f;
                    if (!directSnap && !nearRay && (!nearSurface || middle))
                        continue;
                    DeviceLayout candidate = original;
                    if (!manualBuildDirection)
                        candidate.Yaw = ladder.Yaw;
                    bool previous = landingLadder == ladder.Id && landingEnd == end;
                    Vector3 reference = directSnap ? transform.position : nearRay ? closest : aim;
                    if (nearRay && Mathf.Abs(ray.direction.y) > .05f)
                    {
                        float planeDistance = (edgeHeight - ray.origin.y) / ray.direction.y;
                        if (planeDistance >= 0 && Mathf.Abs(planeDistance - edgeDistance) < 1)
                            reference = ray.GetPoint(planeDistance);
                    }
                    reference.y = edgeHeight;
                    for (int side = 0; side < 4; side++)
                    {
                        Vector3 direction = (side < 2 ? forward : right) * (side % 2 == 0 ? 1 : -1);
                        float height = Mathf.Clamp(edgeHeight - (end == 0 ? 0 : DeviceLayout.PlatformThickness), 0, 5);
                        // Check the slice of a tilted ladder alongside the platform at the selected height.
                        float bottom = Mathf.Clamp((height - ladder.Position.y) / Mathf.Max(.001f, axis.y), 0, DeviceLayout.LadderHeight);
                        float upper = Mathf.Clamp((height + DeviceLayout.PlatformThickness - ladder.Position.y) /
                            Mathf.Max(.001f, axis.y), 0, DeviceLayout.LadderHeight);
                        float reach = Vector3.Dot(axis, direction);
                        float extra = Mathf.Max(0, (reach >= 0 ? upper - along :
                            bottom - along) * reach);
                        float distance = ladder.SideExtent(direction) + candidate.SideExtent(direction) + .025f;
                        Vector3 center = endpoint + direction * (distance + extra);
                        Vector3 tangent = Vector3.Cross(Vector3.up, direction);
                        float extent = ladder.SideExtent(tangent) + candidate.SideExtent(tangent) - .08f;
                        Vector3 lateralAim = nearRay ? reference : aim;
                        center += tangent * Mathf.Clamp(Vector3.Dot(lateralAim - endpoint, tangent), -extent, extent);
                        center.y = height;
                        candidate.Position = center;
                        Vector3 edge = center + Vector3.up * (edgeHeight - center.y);
                        float distanceToEdge = (aim - edge).sqrMagnitude;
                        float range = previous && landingSide == side ? 1.05f : .85f;
                        Vector3 sideAim = reference - (nearRay ? railEdge : endpoint);
                        if (sideAim.sqrMagnitude < .01f)
                            sideAim = Vector3.ProjectOnPlane(ray.direction, Vector3.up);
                        float score = directSnap || nearRay ? (closest - railEdge).sqrMagnitude +
                            .30f * (1 - Vector3.Dot(sideAim.normalized, direction)) : .65f + distanceToEdge;
                        if (previous && landingSide == side)
                            score -= .08f;
                        if ((!directSnap && !nearRay && distanceToEdge > range * range) || score >= nearest ||
                            !MachineInPlacementView(candidate) || !CanPlaceMachine(candidate, out _, out _))
                            continue;
                        nearest = score;
                        snapped = candidate;
                        bestLadder = ladder.Id;
                        bestEnd = end;
                        bestSide = side;
                    }
                }
            }
            landingLadder = bestLadder;
            landingEnd = bestEnd;
            landingSide = bestSide;
            placement = snapped;
            return float.IsFinite(nearest);
        }

        private bool TrySnapPlacementSurface(ref DeviceLayout placement, DeviceLayout aimed, Vector3 aim, bool hasSurface)
        {
            DeviceLayout candidate = placement;
            float heightOffset = placement.Kind == Device.WoodPlatform ? 0 : buildHeight;
            if (aimed.Id != 0 && hasSurface)
            {
                float top = aimed.Kind == Device.Belt ? aim.y + .14f : FactorySimulation.IsLink(aimed.Kind) ? aim.y + .10f : aimed.TopHeight;
                candidate.Position.y = Mathf.Max(placement.Position.y, top + heightOffset + candidate.SideExtent(Vector3.up) + .015f);
                // A sloped belt or line can rise past the aimed point within the platform footprint.
                int steps = aimed.Kind == Device.Belt || FactorySimulation.IsLink(aimed.Kind) ? 10 : 0;
                for (int i = 0; i <= steps; i++, candidate.Position.y += .12f)
                    if (CanPlaceMachine(candidate, out _, out _))
                    {
                        placement = candidate;
                        return true;
                    }
            }
            if (!hasSurface && aimed.Id == 0)
                return false;

            if (placement.Kind == Device.WoodPlatform && pile.Quarry != null)
            {
                float baseHeight = pile.Quarry.PlacementBaseHeight(placement);
                if (baseHeight > placement.Position.y && baseHeight <= 5)
                {
                    candidate = placement;
                    candidate.Position.y = baseHeight + .025f;
                    if (CanPlaceMachine(candidate, out _, out _))
                    {
                        placement = candidate;
                        return true;
                    }
                }
            }
            if (heightOffset != 0)
                return false;

            DeviceLayout original = placement, snapped = placement;
            float nearest = EdgeSnapDistance * EdgeSnapDistance;
            foreach (var other in presented.Values)
            {
                if (!hasSurface && other.Id != aimed.Id)
                    continue;
                Vector3 offset = original.Position - other.Position;
                if (other.Kind == Device.Belt || FactorySimulation.IsLink(other.Kind))
                {
                    float halfWidth = other.Kind == Device.Belt ? .47f : FactorySimulation.LinkThickness(other.Kind) * .71f;
                    foreach (var (start, end) in other.Sections(LinkRoute(other.Id)))
                    {
                        Vector3 span = Vector3.ProjectOnPlane(end - start, Vector3.up);
                        if (span.sqrMagnitude < .001f)
                            continue;
                        float along = Vector3.Dot(original.Position - start, span) / span.sqrMagnitude;
                        if (along < 0 || along > 1)
                            continue;
                        Vector3 edge = Vector3.Lerp(start, end, along);
                        if (original.Position.y > edge.y + .35f || original.TopHeight < edge.y - .20f)
                            continue;
                        Vector3 side = Vector3.Cross(Vector3.up, span).normalized;
                        Consider(edge, side, halfWidth, .04f);
                        Consider(edge, -side, halfWidth, .04f);
                    }
                    continue;
                }
                if (offset.sqrMagnitude > 12 || original.Position.y > other.TopHeight || original.TopHeight < other.Position.y)
                    continue;
                Quaternion yawRotation = Quaternion.Euler(0, other.Yaw, 0);
                Vector3 bodyCenter = other.Position + (other.Rotation * Vector3.up) * Mathf.Clamp(
                    (original.Position.y - other.Position.y) / Mathf.Max(.2f, (other.Rotation * Vector3.up).y), 0, other.BodyHeight);
                Vector3 right = yawRotation * Vector3.right, forward = yawRotation * Vector3.forward;
                ConsiderBodySide(right);
                ConsiderBodySide(-right);
                ConsiderBodySide(forward);
                ConsiderBodySide(-forward);

                void ConsiderBodySide(Vector3 outward)
                {
                    Vector3 tangent = Vector3.Cross(Vector3.up, outward);
                    float lateral = Mathf.Abs(Vector3.Dot(original.Position - bodyCenter, tangent));
                    if (lateral > other.SideExtent(tangent) + original.SideExtent(tangent))
                        return;
                    float keepApart = original.IsStructure || other.IsStructure ? 0 : Mathf.Sqrt(Mathf.Max(0, 3.25f - lateral * lateral));
                    float extent = Mathf.Max(other.SideExtent(outward), keepApart - original.SideExtent(outward));
                    Consider(bodyCenter, outward, extent, .035f);
                }
            }
            placement = snapped;
            return nearest < EdgeSnapDistance * EdgeSnapDistance;

            void Consider(Vector3 center, Vector3 outward, float extent, float gap)
            {
                float offset = Vector3.Dot(original.Position - center, outward);
                if (offset < 0)
                    return;
                candidate = original;
                float separation = extent + original.SideExtent(outward) + gap;
                candidate.Position += outward * (separation - offset);
                float distance = (candidate.Position - original.Position).sqrMagnitude;
                if (distance < nearest && CanPlaceMachine(candidate, out _, out _))
                {
                    nearest = distance;
                    snapped = candidate;
                }
            }
        }

        private bool TrySnapMachine(ref DeviceLayout placement, int aimedBelt, Vector3 aimedPoint, bool hasSurface)
        {
            if (!placement.HasInput && !placement.HasOutput)
                return false;

            const float snapDistance = .75f;
            DeviceLayout original = placement, snapped = placement;
            float nearest = snapDistance * snapDistance;
            foreach (var belt in presented.Values)
            {
                if (belt.Kind != Device.Belt)
                    continue;
                if (original.HasInput && belt.Next == 0)
                    Consider(belt.Id, belt.Output, belt.OutputDirection, input: true);
                if (original.HasOutput)
                    Consider(belt.Id, belt.Input,
                        (belt.JoinLength > 0 ? belt.JoinControl : belt.End) - belt.Position, input: false);
            }
            placement = snapped;
            return nearest < snapDistance * snapDistance;

            void Consider(int beltId, Vector3 port, Vector3 heading, bool input)
            {
                DeviceLayout candidate = original;
                if (!manualBuildDirection && heading.x * heading.x + heading.z * heading.z > .0001f)
                    candidate.Yaw = Mathf.Repeat(Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg, 360);
                Vector3 offset = port - (input ? candidate.InputSnapPoint(port.y) : candidate.Output);
                bool aimed = beltId == aimedBelt && (aimedPoint - port).sqrMagnitude < snapDistance * snapDistance;
                float distance = aimed ? (aimedPoint - port).sqrMagnitude : offset.sqrMagnitude;
                if ((!aimed && (!hasSurface || Mathf.Abs(offset.y) > .24f)) || distance >= nearest)
                    return;

                // Keep the base on its support when the belt is slightly lower than the socket.
                candidate.Position += offset;
                candidate.Position.y = Mathf.Max(aimed ? 0 : original.Position.y, candidate.Position.y);
                if (!CanPlaceMachine(candidate, out int fromBelt, out int toBelt) || (input ? fromBelt : toBelt) != beltId)
                    return;
                nearest = distance;
                snapped = candidate;
            }
        }

        private bool CanPlaceMachine(DeviceLayout placement, out int input, out int output)
        {
            input = placement.HasInput ? placement.FindIncomingBelt(presented.Values) : 0;
            output = placement.HasOutput ? DeviceLayout.FindPort(presented.Values, placement.Output, output: false,
                exclude: input, beltsOnly: true) : 0;
            DeviceLayout source = input != 0 ? presented[input] : default, target = output != 0 ? presented[output] : default;
            return placement.CanJoinBelts(source, target) &&
                (input == 0 || (placement.HasHopper ? placement.ClearsHopper(source) :
                    !placement.OverlapsSection(placement.Position, placement.Position, source))) &&
                !BlocksPlacement(placement, input, 0);
        }

        private bool BlocksPlacement(DeviceLayout placement, int input, int output)
        {
            foreach (var (start, end) in placement.Sections())
            {
                if (pile.BlocksBuilding(placement, start, end))
                    return true;
                foreach (var station in FactorySimulation.ManualStations)
                    if (placement.OverlapsSection(start, end, station))
                        return true;
                foreach (var other in presented.Values)
                    if (other.Id != placement.Id && other.Id != input && other.Id != output &&
                        (FactorySimulation.IsLink(other.Kind)
                            ? FactorySimulation.OverlapsExistingUtility(placement, start, end, other, LinkRoute(other.Id))
                            : placement.OverlapsSection(start, end, other)))
                        return true;
            }
            return false;
        }

        private Vector3[] LinkRoute(int id) => room?.LinkWaypoints.GetValueOrDefault(id);

        internal void SelectSlot(int slot)
        {
            if (slot == SelectedSlot && (!selection.HasValue || buildSlot == slot))
            {
                placementSuspended = false;
                return;
            }
            CancelDropCharge();
            SelectedSlot = slot;
            if (selection.HasValue)
                StopBuilding();
            Act(new WorkRequest { Action = Work.SelectSlot });
        }

        internal PoseRequest CurrentPose => new()
        {
            Position = transform.position, Yaw = yaw, Pitch = pitch, Slot = (byte)SelectedSlot,
            Crouching = crouching, Motion = motion
        };

        internal void Act(WorkRequest action)
        {
            action.Slot = (byte)SelectedSlot;
            action.EyeHeight = eyes.transform.localPosition.y;
            room.Act(action, CurrentPose);
        }

        private void SyncVisitors()
        {
            missing.Clear();
            foreach (int id in visitors.Keys)
                if (!room.Players.ContainsKey(id))
                    missing.Add(id);
            foreach (int id in missing)
            {
                Destroy(visitors[id].Root);
                Destroy(visitors[id].Nameplate.gameObject);
                visitors.Remove(id);
            }
            if (room.Players.Count == 0)
                return;

            GeometryUtility.CalculateFrustumPlanes(eyes, frustum);
            Vector3 eye = eyes.transform.position;
            foreach (var pair in room.Players)
            {
                if (pair.Key == room.Self)
                    continue;

                var remote = pair.Value;
                float height = WorkshopAvatars.Height(remote.Avatar);
                Vector3 center = remote.Position + Vector3.up * (height * .55f);
                Vector3 sight = eye - center;
                float horizontalDistance = sight.x * sight.x + sight.z * sight.z;
                bool visible = horizontalDistance > .74f * .74f && sight.sqrMagnitude < 37 * 37 &&
                    GeometryUtility.TestPlanesAABB(frustum, new Bounds(center, new Vector3(1.5f, height, 1.5f))) &&
                    (!Physics.Linecast(eye, center, 1 << OccluderLayer, QueryTriggerInteraction.Ignore) ||
                     !Physics.Linecast(eye, remote.Position + Vector3.up * (height * .9f), 1 << OccluderLayer, QueryTriggerInteraction.Ignore));

                if (!visitors.TryGetValue(pair.Key, out var visitor))
                {
                    var avatar = new GameObject(WorkshopAvatars.Name(remote.Avatar));
                    avatar.transform.SetPositionAndRotation(remote.Position, Quaternion.Euler(0, remote.Yaw, 0));
                    GameObject model = stage.LoadAvatar(remote.Avatar, avatar.transform);
                    if (model == null)
                        model = Cube("Suit", avatar.transform, new Vector3(0, height * .45f, 0), new Vector3(.62f, height * .9f, .44f), safety, false);
                    visitor = new Visitor
                    {
                        Root = avatar, Model = model, Animator = model.GetComponent<Animator>(),
                        Nameplate = app.CreateNameplate(),
                        Sample = Rock("Carried sample", avatar.transform, new Vector3(.34f, height * .60f, .28f), Vector3.one * .105f, ore)
                    };
                    visitors.Add(pair.Key, visitor);
                }

                var body = visitor.Root.transform;
                Vector3 next = Vector3.Lerp(body.position, remote.Position, 1 - Mathf.Exp(-13 * Time.deltaTime));
                if (visitor.Model.activeSelf != visible)
                    visitor.Model.SetActive(visible);
                if (visible)
                {
                    float speed = new Vector2(next.x - body.position.x, next.z - body.position.z).magnitude / Mathf.Max(.001f, Time.deltaTime);
                    WorkshopAvatars.Animate(visitor.Animator, remote.Motion, speed, Time.deltaTime);
                }
                bool showRock = visible && remote.Holding;
                if (visitor.Sample.activeSelf != showRock)
                    visitor.Sample.SetActive(showRock);
                body.SetPositionAndRotation(next, Quaternion.Slerp(body.rotation, Quaternion.Euler(0, remote.Yaw, 0), 1 - Mathf.Exp(-13 * Time.deltaTime)));
                Vector3 head = next + Vector3.up * (height * (remote.Motion == PlayerMotion.Crouch ? .70f : 1f) + .23f);
                Vector3 marker = eyes.WorldToViewportPoint(head);
                bool showName = marker.z > 0 && marker.x >= 0 && marker.x <= 1 && marker.y >= 0 && marker.y <= 1;
                visitor.Nameplate.enabled = showName;
                if (showName)
                {
                    visitor.Nameplate.text = remote.Name;
                    var point = new Vector2(marker.x, marker.y);
                    visitor.Nameplate.rectTransform.anchorMin = visitor.Nameplate.rectTransform.anchorMax = point;
                }
            }
        }

        private void LateUpdate()
        {
            foreach (var rotor in windRotors.Values)
                rotor.Rotate(0, 0, 100 * Time.deltaTime);
            if (room == null || eyes == null || !eyes.isActiveAndEnabled)
                return;

            ShowHeldItem();
            if (!SystemInfo.supportsInstancing)
                return;
            pile.Render();
            GeometryUtility.CalculateFrustumPlanes(eyes, frustum);
            Vector3 cameraPosition = eyes.transform.position;
            int count = 0;
            foreach (var entry in room.DeviceMotions)
            {
                if (!presented.TryGetValue(entry.Key, out var belt) || belt.Kind != Device.Belt)
                    continue;
                Vector3 center = (belt.Position + belt.End) * .5f;
                if ((cameraPosition - center).sqrMagnitude > 22 * 22 ||
                    !GeometryUtility.TestPlanesAABB(frustum, new Bounds(center, Abs(belt.End - belt.Position) + Vector3.one)))
                    continue;
                DeviceMotion motion = entry.Value;
                foreach (float progress in motion.Progress)
                {
                    float phase = MotionPhase(belt, motion.At, progress);
                    AddBeltStone(belt.BeltStonePoint(phase), belt.BeltStoneRotation, ref count);
                    if (count == samples.Length)
                        break;
                }
                if (count == samples.Length)
                    break;
            }
            if (count > 0)
            {
                var settings = new RenderParams(ore)
                {
                    camera = eyes, shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false,
                    worldBounds = new Bounds(cameraPosition, new Vector3(48, 14, 48))
                };
                Graphics.RenderMeshInstanced(settings, stoneMesh, 0, samples, count);
            }
        }

        private void AddBeltStone(Vector3 position, Quaternion rotation, ref int count)
        {
            float diameter = 2 * WorkshopNetwork.RockRadius(fromBelt: true);
            for (int i = 0; i < count; i++)
                if ((samples[i].GetPosition() - position).sqrMagnitude < diameter * diameter)
                    return;
            samples[count++] = Matrix4x4.TRS(position, rotation, Vector3.one * BeltRockSize);
        }

        private float MotionPhase(DeviceLayout layout, double at, float progress)
        {
            float elapsed = Mathf.Clamp((float)(motionTime - at), 0, 1f / FactorySimulation.TickRate);
            return Mathf.Clamp01(progress + elapsed * FactorySimulation.TickRate / FactorySimulation.TravelTicks(layout));
        }

        private static void PoseArm(Arm arm, float yaw, float radius, float height, float grip)
        {
            // Solve the two equal-length links in the turret's vertical plane, with the elbow above the wrist.
            float rise = height - arm.Turret.localPosition.y;
            float reach = new Vector2(radius, rise).magnitude;
            float fold = Mathf.Acos(Mathf.Clamp01(reach / (2 * ArmLinkLength))) * Mathf.Rad2Deg;
            float shoulder = -Mathf.Atan2(rise, radius) * Mathf.Rad2Deg - fold;
            float elbow = 2 * fold;
            arm.Turret.localRotation = Quaternion.Euler(0, yaw, 0);
            arm.Shoulder.localRotation = Quaternion.Euler(shoulder, 0, 0);
            arm.Elbow.localRotation = Quaternion.Euler(elbow, 0, 0);
            arm.Claw.localRotation = Quaternion.Euler(-shoulder - elbow, 0, 0);
            float jaw = Mathf.Lerp(.19f, .105f, grip);
            arm.Left.localPosition = Vector3.left * jaw;
            arm.Right.localPosition = Vector3.right * jaw;
            arm.Stone.SetActive(grip >= .99f);
        }

        private static void PoseFeederCycle(Arm arm, float phase)
        {
            float Ease(float start, float end) => Mathf.SmoothStep(0, 1, Mathf.InverseLerp(start, end, phase));
            float approach = Ease(.23f, .40f);
            float lift = Ease(.46f, .58f);
            float lower = Ease(.83f, .97f);
            float sweep = Ease(.06f, .23f) * (1 - Ease(.58f, .83f));
            float pickupYaw = Mathf.Atan2(arm.Pickup.x, arm.Pickup.z) * Mathf.Rad2Deg;
            float pickupRadius = new Vector2(arm.Pickup.x, arm.Pickup.z).magnitude;
            float carryHeight = Mathf.Max(1.55f, arm.Pickup.y + .50f);
            float reachForPickup = approach * (1 - lift);
            float radius = Mathf.Lerp(ArmDrop.z, pickupRadius, reachForPickup);
            float height = Mathf.Lerp(ArmDrop.y, carryHeight, Ease(0, .06f) * (1 - lower));
            height = Mathf.Lerp(height, arm.Pickup.y, reachForPickup);
            float grip = Ease(.40f, .46f) * (1 - Ease(.97f, 1));
            PoseArm(arm, pickupYaw * sweep, radius, height, grip);
        }

        private void AnimateMachines()
        {
            foreach (var entry in arms)
            {
                Arm arm = entry.Value;
                var layout = presented[entry.Key];
                bool active = room.DeviceMotions.TryGetValue(entry.Key, out var motion);
                float phase = active ? MotionPhase(layout, motion.At, motion.Progress[0]) : 0;
                if (active && (arm.Previous < 0 || phase < arm.Previous))
                {
                    arm.HasPickup = pile.TryPickupPoint(layout, out var point);
                    if (arm.HasPickup)
                        arm.Pickup = arm.Turret.parent.InverseTransformPoint(point) + Vector3.up * StonePile.FeederGripOffset;
                }
                arm.Previous = active ? phase : -1;
                if (active && arm.HasPickup)
                    PoseFeederCycle(arm, phase);
                else
                    PoseArm(arm, 0, ArmDrop.z, ArmDrop.y, 0);
            }
            foreach (var entry in hopperStones)
            {
                bool active = room.DeviceMotions.TryGetValue(entry.Key, out var motion);
                entry.Value.SetActive(active);
                if (!active)
                    continue;
                var layout = presented[entry.Key];
                float phase = MotionPhase(layout, motion.At, motion.Progress[0]);
                entry.Value.transform.localPosition = new Vector3(0, Mathf.Lerp(.84f, .65f, phase), Mathf.Lerp(-1, 0, phase));
                entry.Value.transform.localScale = Vector3.one * Mathf.Lerp(.16f, .02f, Mathf.InverseLerp(.65f, 1, phase));
            }
        }

        private static Vector3 Abs(Vector3 value) => new(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));

        private void OnDisable()
        {
            CancelRemoval();
            CancelDropCharge();
        }

        private void OnDestroy()
        {
            pile?.Dispose();
            if (room != null)
            {
                room.LayoutChanged -= Apply;
                room.DropChanged -= ShowDroppedStone;
                room.StoneThrown -= ShowCrusherThrow;
            }
            foreach (var value in devices.Values)
                Destroy(value);
            foreach (var value in droppedStones.Values)
                Destroy(value);
            foreach (var value in visitors.Values)
            {
                Destroy(value.Root);
                if (value.Nameplate != null)
                    Destroy(value.Nameplate.gameObject);
            }
            if (preview != null)
                Destroy(preview);
            if (ghost != null)
                Destroy(ghost);
            if (arrowMesh != null)
                Destroy(arrowMesh);
            if (throwMaterial != null)
                Destroy(throwMaterial);
            Destroy(platformWood);
        }

        public static string Label(Device kind) => kind switch
        {
            Device.Feeder => "机械臂", Device.Scanner => "扫描机", Device.Crusher => "粉碎机",
            Device.Dissolver => "浆解石", Device.Ladder => "梯子", Device.WoodPlatform => "木平台",
            Device.IndustrialArm => "工业机械臂", Device.IndustrialScanner => "工业扫描机", Device.IndustrialCrusher => "工业粉碎机",
            Device.WindTurbine => "风力发电机", Device.OilPump => "采油机", Device.Refinery => "炼油机",
            Device.OilGenerator => "油力发电机", Device.Wire => "电线", Device.OilPipe => "油管", _ => "传送带"
        };
    }
}

