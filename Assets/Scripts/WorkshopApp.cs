using System;
using Mirror;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Tomorin
{
    public sealed partial class WorkshopApp : MonoBehaviour
    {
        private static readonly Color Panel = Tone(0x172731);
        private static readonly Color Control = Tone(0x243944);
        private static readonly Color Hover = Tone(0x345666);
        private static readonly Color Accent = Tone(0x89E5D0);
        private static readonly Color Ink = Tone(0xEFEBE1);
        private static readonly Color Muted = Tone(0xAEC0C4);
        private static readonly Color Warm = Tone(0xF6AE70);
        private static readonly Vector2 TopLeft = new(0, 1);
        private static readonly Vector2 Middle = new(.5f, .5f);

        private WorkshopNetwork room;
        private WorkshopMenu menu;
        private WorkshopView world;
        private Font font;
        private RectTransform screen, hud, nameplates, hotbar;
        private Text money, remaining;
        private WorkshopCrosshair crosshair;
        private readonly Image[] slotFrames = new Image[FactorySimulation.SlotCount];
        private readonly RawImage[] slotItems = new RawImage[FactorySimulation.SlotCount];
        private readonly Image[] slotBackgrounds = new Image[FactorySimulation.SlotCount];
        private readonly WorkshopInventoryPointer[] slotPointers = new WorkshopInventoryPointer[FactorySimulation.SlotCount];
        private static readonly Color Ice = Tone(0xB5F4FC);
        private static readonly Color NightGlass = new(.035f, .075f, .13f, .91f);
        private const string LookPref = "Tomorin.LookSensitivity";

        internal static float MouseSensitivity { get; private set; } = 1f;
        private UniversalRenderPipelineAsset renderSettings;
        private float readAt;
        private int lastHudSlot = -1;
        private InventoryItem[] lastHudItems;
        private Text victory;

        public WorkshopNetwork Room => room;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            string active = SceneManager.GetActiveScene().name;
            if (active != "MainMenu" && active != "FindStone")
                return;
            var container = new GameObject("Tomorin Workshop");
            container.SetActive(false);
            DontDestroyOnLoad(container);
            var app = container.AddComponent<WorkshopApp>();
            app.Initialize();
            container.SetActive(true);
        }

        private void Initialize()
        {
            Application.runInBackground = true;
            WorkshopPreferences.ApplyFramePacing();
            WorkshopPreferences.ApplyFullscreen();
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                renderSettings = Instantiate(urp);
                renderSettings.supportsCameraDepthTexture = false;
                renderSettings.supportsCameraOpaqueTexture = false;
                renderSettings.supportsHDR = false;
                renderSettings.msaaSampleCount = 2;
                renderSettings.renderScale = 1;
                renderSettings.shadowDistance = 0;
                QualitySettings.renderPipeline = renderSettings;
            }
            var transport = gameObject.AddComponent<RelayTransport>();
            room = gameObject.AddComponent<WorkshopNetwork>();
            room.Configure(transport);
            room.RoomChanged += ChangeRoom;
            SceneManager.sceneLoaded += SetupScene;

            font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Arial" }, 20);
            var events = new GameObject("Workshop events", typeof(EventSystem));
            events.transform.SetParent(transform, false);
            events.AddComponent<InputSystemUIInputModule>().AssignDefaultActions();

            MouseSensitivity = Mathf.Clamp(PlayerPrefs.GetFloat(LookPref, 1f), .25f, 2f);
            AudioListener.volume = WorkshopPreferences.MasterVolume;
            _ = WorkshopPreferences.PlayerName;
            StartAudio();
            SetupScene(SceneManager.GetActiveScene(), LoadSceneMode.Single);
        }

        private async void Start()
        {
            if (SceneManager.GetActiveScene().name != "FindStone")
                return;

            await room.HostWorkshop(FactorySimulation.Sizes[0], online: false, port: 0);
            if (!string.IsNullOrEmpty(room.Error))
                ChangeRoom();
        }

        private RectTransform MakeCanvas(string name)
        {
            var canvasObject = new GameObject(name, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasObject.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600, 900);
            scaler.matchWidthOrHeight = .45f;
            return canvasObject.GetComponent<RectTransform>();
        }

        private void BuildGameplayInterface()
        {
            screen = MakeCanvas("Workshop interface");
            nameplates = Full("Player names", screen, null);
            BuildHud();
            facilityText = CenterText(hud, "", 19, Ice, new Vector2(0, -86), new Vector2(620, 54));
            BuildIncomeFeedback();
            BuildAutomationPanels();
            BuildPause();
        }

        internal Text CreateNameplate()
        {
            var label = CenterText(nameplates, "", 23, Color.white, Vector2.zero, new Vector2(520, 38));
            label.supportRichText = false;
            ShadowText(label, new Vector2(1, -2));
            return label;
        }

        private void BuildHud()
        {
            hud = Full("Gameplay HUD", screen, null);
            var stats = Box("Workshop counters", hud, TopLeft, new Vector2(29, -30), new Vector2(340, 113), NightGlass);
            Box("Counters edge", stats, TopLeft, Vector2.zero, new Vector2(3, 113), Ice);
            money = TextAt(stats, "", 43, Ink, new Vector2(20, -8), new Vector2(307, 56));
            money.fontStyle = FontStyle.Bold;
            remaining = TextAt(stats, "", 23, Ice, new Vector2(23, -65), new Vector2(303, 39));

            var result = Box("Victory result", hud, new Vector2(.5f, 1), new Vector2(0, -56), new Vector2(374, 50), NightGlass);
            victory = CenterText(result, "", 24, Warm, Vector2.zero, new Vector2(354, 44));
            victory.fontStyle = FontStyle.Bold;
            result.gameObject.SetActive(false);

            hotbar = Box("Hotbar", hud, new Vector2(.5f, 0), new Vector2(0, 32), new Vector2(638, 64), null);
            hotbar.pivot = new Vector2(.5f, 0);
            for (int i = 0; i < slotFrames.Length; i++)
            {
                var slot = Box($"Slot {i + 1}", hotbar, TopLeft, new Vector2(i * 72, 0), new Vector2(62, 62), Control);
                slotFrames[i] = slot.GetComponent<Image>();
                slotBackgrounds[i] = Box("Slot interior", slot, Middle, Vector2.zero, new Vector2(58, 58), NightGlass).GetComponent<Image>();
                TextAt(slot, (i + 1).ToString(), 15, Ice, new Vector2(7, -5), new Vector2(26, 19));
                slotItems[i] = AddItemIcon(slot, new Vector2(45, 45));
                slotItems[i].rectTransform.anchoredPosition = new Vector2(4, -4);
                slotPointers[i] = slot.gameObject.AddComponent<WorkshopInventoryPointer>();
                slotPointers[i].App = this;
                slotPointers[i].Item.Slot = (byte)i;
            }
        }

        private static void ShadowText(Text text, Vector2 offset)
        {
            var shadow = text.gameObject.AddComponent<Shadow>();
            shadow.effectColor = new Color(.015f, .035f, .06f, .9f);
            shadow.effectDistance = offset;
        }

        private void RefreshHud()
        {
            lastHudSlot = world.SelectedSlot;
            lastHudItems = room.Result.Items;
            var status = room.Status;
            money.text = $"¥ {status.Money:N0}";
            remaining.text = $"剩余石头  {Math.Max(0, status.Total - status.Drawn):N0}";
            victory.transform.parent.gameObject.SetActive(status.Discovery != 0);
            if (status.Discovery != 0)
                victory.text = status.TargetDestroyed ? "胜利，原石已销毁" : "胜利，已找到原石";
            for (int i = 0; i < slotFrames.Length; i++)
            {
                slotFrames[i].color = !BagOpen && i == world.SelectedSlot ? Ice : Control;
                slotBackgrounds[i].color = BagOpen ? Panel : NightGlass;
                var item = new InventoryItem { Slot = (byte)i };
                if (room.Result.Items != null)
                    foreach (var entry in room.Result.Items)
                        if (entry.Slot == i)
                        {
                            item = entry;
                            break;
                        }
                slotPointers[i].Item = item;
                SetItemIcon(slotItems[i], item.Kind, new Vector2(40, 40));
            }
        }

        private void ChangeRoom()
        {
            ClearProductionFeedback();
            string scene = room.InWorkshop ? "FindStone" : "MainMenu";
            Scene active = SceneManager.GetActiveScene();
            if (scene == active.name)
            {
                if (menu == null)
                    SetupScene(active, LoadSceneMode.Single);
            }
            else if (menu != null)
            {
                menu.FadeOut(() =>
                {
                    if (room.InWorkshop)
                        SceneManager.LoadScene(scene);
                    else
                        menu.FadeIn();
                });
            }
            else
                SceneManager.LoadScene(scene);
        }

        private void SetupScene(Scene scene, LoadSceneMode mode)
        {
            if (room == null)
                return;
            if (scene.name == "MainMenu")
            {
                Time.timeScale = 1;
                BuildFront();
                menu = FindAnyObjectByType<WorkshopMenu>();
                menu?.Bind(this);
                SetCursor(false);
                return;
            }

            if (scene.name != "FindStone" || !room.InWorkshop || world != null)
                return;

            paused = false;
            room.SimulationPaused = false;
            Time.timeScale = 1;
            crosshair = FindAnyObjectByType<WorkshopCrosshair>();
            world = new GameObject("Local worker").AddComponent<WorkshopView>();
            world.Initialize(this, room, FindAnyObjectByType<WorkshopStage>(), crosshair);
            world.InputOpen = true;
            BuildGameplayInterface();
            RefreshHud();
            SetCursor(true);
        }

        private static void SetCursor(bool captured)
        {
            if (EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(null);
            Cursor.lockState = captured ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !captured;
        }

        private void Update()
        {
            UpdateWorkshopMusic();
            if (world == null || !room.InWorkshop)
            {
                if (menu != null && menu.IsLeaving)
                    return;

                if (front != null && front.gameObject.activeSelf)
                {
                    joinAction.interactable = !room.Connecting;
                    joinError.text = saveError.text = room.Error;
                    if ((Keyboard.current?.escapeKey.wasPressedThisFrame ?? false) &&
                        EventSystem.current.currentSelectedGameObject == null)
                    {
                        if (settings != null && settings.gameObject.activeInHierarchy)
                            CloseSettings();
                        else if (stoneCount.gameObject.activeInHierarchy)
                            stoneCount.gameObject.SetActive(false);
                        else if (confirmation.gameObject.activeInHierarchy)
                            confirmation.gameObject.SetActive(false);
                        else
                            CloseFront();
                    }
                }
                return;
            }

            var keyboard = Keyboard.current;
            if (keyboard?.escapeKey.wasPressedThisFrame ?? false)
            {
                if (AutomationOpen || BagOpen)
                    CloseWorkshopPanels();
                else if (ProgressOpen)
                    CloseProgress();
                else if (settings != null && settings.gameObject.activeInHierarchy)
                    CloseSettings();
                else if (!world.CancelBuildPath())
                    SetPause(!paused);
            }
            else if (!paused && (keyboard?.tKey.wasPressedThisFrame ?? false))
            {
                if (ProgressOpen)
                    CloseProgress();
                else
                    OpenProgress();
            }
            else if (!paused && !ProgressOpen && (keyboard?.tabKey.wasPressedThisFrame ?? false))
                ToggleWorkshopPanel(false);
            else if (!paused && !ProgressOpen && (keyboard?.bKey.wasPressedThisFrame ?? false))
                ToggleWorkshopPanel(true);

            if (paused)
                UpdatePause();
            else if (!AutomationOpen && !BagOpen && !ProgressOpen)
                crosshair.SetTarget(world.HasInteractionTarget);
            RefreshAutomation();
            RefreshFacility();
            UpdateProductionFeedback();
            if (world.SelectedSlot != lastHudSlot || lastHudItems != room.Result.Items || Time.unscaledTime >= readAt)
            {
                readAt = Time.unscaledTime + .15f;
                RefreshHud();
            }
            UpdateItemInteraction(keyboard, Mouse.current);
        }

        private RectTransform Full(string label, RectTransform parent, Color? color)
        {
            var rect = Box(label, parent, Vector2.zero, Vector2.zero, Vector2.zero, color);
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return rect;
        }

        private static RectTransform Box(string label, RectTransform parent, Vector2 anchor, Vector2 position, Vector2 size, Color? color)
        {
            var obj = new GameObject(label, typeof(RectTransform));
            var rect = obj.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = anchor == Middle ? Middle : TopLeft;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            if (color.HasValue)
            {
                var img = obj.AddComponent<Image>();
                img.color = color.Value;
                img.raycastTarget = false;
            }
            return rect;
        }

        private Text TextAt(RectTransform parent, string content, int size, Color color, Vector2 at, Vector2 scale) =>
            Label(parent, content, size, color, TopLeft, at, scale, TextAnchor.MiddleLeft);

        private Text CenterText(RectTransform parent, string content, int size, Color color, Vector2 at, Vector2 scale) =>
            Label(parent, content, size, color, Middle, at, scale, TextAnchor.MiddleCenter);

        private Text Label(RectTransform parent, string content, int size, Color color, Vector2 anchor, Vector2 position, Vector2 scale, TextAnchor align)
        {
            var obj = Box("Text", parent, anchor, position, scale, null);
            var text = obj.gameObject.AddComponent<Text>();
            text.font = font;
            text.fontSize = size;
            text.alignment = align;
            text.color = color;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            text.text = content;
            return text;
        }

        private Button Click(RectTransform parent, string label, Vector2 position, Vector2 size, Action callback)
        {
            var rect = Box(label, parent, TopLeft, position, size, Control);
            var image = rect.GetComponent<Image>();
            image.raycastTarget = true;
            image.color = Color.white;
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.colors = new ColorBlock
            {
                normalColor = Control, highlightedColor = Hover,
                pressedColor = Control, selectedColor = Control,
                disabledColor = Panel, colorMultiplier = 1, fadeDuration = .10f
            };
            CenterText(rect, label, 18, Ink, Vector2.zero, size - new Vector2(12, 1));
            button.onClick.AddListener(() =>
            {
                EventSystem.current.SetSelectedGameObject(null);
                callback();
            });
            return button;
        }

        private static Color32 Tone(int hex) => new((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex, 255);

        private void OnDestroy()
        {
            Time.timeScale = 1;
            SceneManager.sceneLoaded -= SetupScene;
            if (room != null)
            {
                room.RoomChanged -= ChangeRoom;
                room.ProductionReceived -= ReceiveProduction;
            }
            ClearProductionFeedback();
            if (renderSettings != null)
                Destroy(renderSettings);
            if (font != null)
                Destroy(font);
        }
    }
}

