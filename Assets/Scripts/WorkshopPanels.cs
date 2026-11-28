using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Tomorin
{
    public sealed partial class WorkshopApp
    {
        private RectTransform front, saves, join, settings, pause, confirmation, stoneCount;
        private Text[] saveLabels;
        private Text joinError, saveError, pauseError, onlineLabel;
        private Button joinAction, onlineAction;
        private Action settingsBack;
        private int pendingSlot;
        private bool replaceSlot;
        private bool paused;
        private AudioSource music;

        private void BuildFront()
        {
            front = MakeCanvas("Menu panels");
            front.GetComponent<Canvas>().sortingOrder = 1;
            saves = PanelAt(front, "Save slots", new Vector2(650, 648));
            TextAt(saves, "存档", 36, Ink, new Vector2(32, -20), new Vector2(420, 56));
            Click(saves, "返回", new Vector2(494, -27), new Vector2(123, 45), CloseFront);
            saveLabels = new Text[WorkshopSaves.SlotCount];
            for (int i = 0; i < saveLabels.Length; i++)
            {
                int index = i;
                Vector2 at = new(32 + i % 2 * 299, -103 - i / 2 * 105);
                var button = Click(saves, "", at, new Vector2(286, 84), () =>
                {
                    if (WorkshopSaves.HasSlot(index))
                        room.PlaySlot(index, false);
                    else
                        SelectStoneCount(index, false);
                });
                saveLabels[i] = button.GetComponentInChildren<Text>();
                saveLabels[i].fontSize = 23;
                var right = button.gameObject.AddComponent<SaveSlotPointer>();
                right.RightClick = () => ConfirmOverwrite(index);
            }
            saveError = TextAt(saves, "", 18, Warm, new Vector2(32, -550), new Vector2(585, 60));

            confirmation = Full("Overwrite confirmation", saves, new Color(0, 0, 0, .76f));
            confirmation.GetComponent<Image>().raycastTarget = true;
            var question = Box("Question", confirmation, Middle, Vector2.zero, new Vector2(595, 230), NightGlass);
            CenterText(question, "你是否覆盖并创建新存档？", 32, Ink, new Vector2(0, 42), new Vector2(570, 57));
            Click(question, "是", new Vector2(50, -127), new Vector2(226, 53), () =>
            {
                confirmation.gameObject.SetActive(false);
                SelectStoneCount(pendingSlot, true);
            });
            Click(question, "否", new Vector2(319, -127), new Vector2(226, 53), () => confirmation.gameObject.SetActive(false));

            stoneCount = Full("New save stone count", saves, new Color(0, 0, 0, .76f));
            stoneCount.GetComponent<Image>().raycastTarget = true;
            var scale = Box("Stone count options", stoneCount, Middle, Vector2.zero, new Vector2(595, 240), NightGlass);
            CenterText(scale, "石头数量", 33, Ink, new Vector2(0, 59), new Vector2(470, 54));
            string[] quantities = { "1亿", "5亿", "10亿" };
            for (int i = 0; i < quantities.Length; i++)
            {
                long total = FactorySimulation.Sizes[i];
                Click(scale, quantities[i], new Vector2(49 + i * 171, -104), new Vector2(155, 57), () =>
                {
                    stoneCount.gameObject.SetActive(false);
                    room.PlaySlot(pendingSlot, replaceSlot, total);
                });
            }
            Click(scale, "返回", new Vector2(220, -178), new Vector2(155, 41), () => stoneCount.gameObject.SetActive(false));

            join = PanelAt(front, "Join room", new Vector2(530, 392));
            Click(join, "返回", new Vector2(399, -15), new Vector2(104, 39), CloseFront);
            CenterText(join, "输入房间码", 36, Ink, new Vector2(0, 107), new Vector2(340, 57));
            var code = Input(join, "Room code", new Vector2(105, -136), new Vector2(320, 57), TextAnchor.MiddleCenter);
            code.characterLimit = 16;
            joinAction = Click(join, "加入房间", new Vector2(105, -215), new Vector2(320, 55),
                async () => await room.JoinWorkshop(code.text));
            joinError = CenterText(join, "", 17, Warm, new Vector2(0, -128), new Vector2(470, 62));
            saves.parent.gameObject.SetActive(false);
            join.parent.gameObject.SetActive(false);
            front.gameObject.SetActive(false);
        }

        internal void ShowSaveSlots()
        {
            ShowFront();
            for (int i = 0; i < saveLabels.Length; i++)
                saveLabels[i].text = $"存档 {i + 1}    {(WorkshopSaves.HasSlot(i) ? "已有存档" : "空")}";
            saveError.text = "";
            confirmation.gameObject.SetActive(false);
            stoneCount.gameObject.SetActive(false);
            saves.parent.gameObject.SetActive(true);
        }

        private void ConfirmOverwrite(int slot)
        {
            if (!WorkshopSaves.HasSlot(slot) || room.Connecting)
                return;
            pendingSlot = slot;
            EventSystem.current.SetSelectedGameObject(null);
            confirmation.gameObject.SetActive(true);
        }

        private void SelectStoneCount(int slot, bool overwrite)
        {
            if (room.Connecting)
                return;
            pendingSlot = slot;
            replaceSlot = overwrite;
            EventSystem.current.SetSelectedGameObject(null);
            stoneCount.gameObject.SetActive(true);
        }

        internal void ShowJoin()
        {
            ShowFront();
            joinError.text = "";
            join.parent.gameObject.SetActive(true);
        }

        private void ShowFront()
        {
            room.ClearError();
            EventSystem.current.SetSelectedGameObject(null);
            front.gameObject.SetActive(true);
            saves.parent.gameObject.SetActive(false);
            join.parent.gameObject.SetActive(false);
        }

        private void CloseFront()
        {
            EventSystem.current.SetSelectedGameObject(null);
            front.gameObject.SetActive(false);
        }

        private RectTransform PanelAt(RectTransform canvas, string name, Vector2 size)
        {
            var shade = Full(name, canvas, new Color(.02f, .045f, .075f, .6f));
            shade.GetComponent<Image>().raycastTarget = true;
            return Box(name + " panel", shade, Middle, Vector2.zero, size, NightGlass);
        }

        private InputField Input(RectTransform parent, string name, Vector2 at, Vector2 size, TextAnchor alignment)
        {
            var rect = Box(name, parent, TopLeft, at, size, Control);
            var image = rect.GetComponent<Image>();
            image.raycastTarget = true;
            var field = rect.gameObject.AddComponent<InputField>();
            field.targetGraphic = image;
            field.navigation = new Navigation { mode = Navigation.Mode.None };
            field.lineType = InputField.LineType.SingleLine;
            field.textComponent = TextAt(rect, "", 23, Ink, new Vector2(12, 0), size - new Vector2(24, 0));
            field.textComponent.alignment = alignment;
            field.textComponent.horizontalOverflow = HorizontalWrapMode.Overflow;
            return field;
        }

        private void BuildPause()
        {
            pause = PanelAt(screen, "Pause", new Vector2(446, 480));
            CenterText(pause, "暂停", 38, Ink, new Vector2(0, 174), new Vector2(365, 55));
            Vector2 size = new(334, 54);
            Click(pause, "回到游戏", new Vector2(56, -111), size, () => SetPause(false));
            onlineAction = Click(pause, "开放多人", new Vector2(56, -179), size, async () =>
            {
                if (room.Code.Length > 0)
                    GUIUtility.systemCopyBuffer = room.Code;
                else
                    await room.OpenMultiplayer();
            });
            onlineLabel = onlineAction.GetComponentInChildren<Text>();
            Click(pause, "设置", new Vector2(56, -247), size, ShowSettings);
            Click(pause, "退出至主菜单", new Vector2(56, -315), size, () =>
            {
                SetPause(false);
                if (world != null)
                    room.LeaveFrom(world.CurrentPose);
                else
                    room.Leave();
            });
            pauseError = CenterText(pause, "", 16, Warm, new Vector2(0, -165), new Vector2(390, 63));
            pause.parent.gameObject.SetActive(false);
        }

        private void SetPause(bool active)
        {
            paused = active;
            pause.parent.gameObject.SetActive(active);
            hud.gameObject.SetActive(!active);
            crosshair.gameObject.SetActive(!active);
            world.InputOpen = !active;
            UpdatePause();
            SetCursor(!active);
        }

        private void UpdatePause()
        {
            bool freeze = paused && !room.Online;
            room.SimulationPaused = freeze;
            Time.timeScale = freeze ? 0 : 1;
            onlineAction.interactable = room.Code.Length > 0 || (!room.Online && !room.OpeningRelay);
            onlineLabel.text = room.Code.Length > 0 ? room.Code : room.OpeningRelay ? "正在开放…" : "开放多人";
            pauseError.text = room.Error;
        }

        internal void ShowSettings()
        {
            bool inGame = room.InWorkshop;
            RectTransform parent = inGame ? screen : front;
            if (!inGame)
                ShowFront();
            if (settings == null || settings.parent.parent != parent)
                BuildSettings(parent);
            if (inGame)
                pause.parent.gameObject.SetActive(false);
            settingsBack = inGame ? () => pause.parent.gameObject.SetActive(true) : CloseFront;
            settings.parent.gameObject.SetActive(true);
            EventSystem.current.SetSelectedGameObject(null);
        }

        private void CloseSettings()
        {
            PlayerPrefs.Save();
            settings.parent.gameObject.SetActive(false);
            EventSystem.current.SetSelectedGameObject(null);
            settingsBack();
        }

        private void BuildSettings(RectTransform parent)
        {
            settings = PanelAt(parent, "Settings", new Vector2(1080, 520));
            settings.parent.GetComponent<Image>().color = new Color(.02f, .045f, .075f, .82f);
            settings.GetComponent<Image>().color = Tone(0x0E1E2C);
            Box("Header rule", settings, TopLeft, new Vector2(32, -77), new Vector2(1016, 1), Hover);
            TextAt(settings, "设置", 36, Ink, new Vector2(32, -18), new Vector2(180, 47)).fontStyle = FontStyle.Bold;
            Click(settings, "返回", new Vector2(924, -21), new Vector2(124, 42), CloseSettings);

            var audio = SettingsSection("音量", new Vector2(32, -96), new Vector2(468, 248));
            VolumeSlider(audio, "主音量", "Tomorin.MasterVolume", 53, WorkshopPreferences.MasterVolume,
                value => AudioListener.volume = value);
            VolumeSlider(audio, "音乐音量", "Tomorin.MusicVolume", 116, WorkshopPreferences.MusicVolume,
                value => music.volume = value);
            VolumeSlider(audio, "音效音量", "Tomorin.EffectsVolume", 179, WorkshopPreferences.EffectsVolume,
                SetEffectsVolume);

            var profile = SettingsSection("玩家名称", new Vector2(32, -364), new Vector2(468, 124));
            var name = Input(profile, "Player name", new Vector2(20, -55), new Vector2(319, 45), TextAnchor.MiddleLeft);
            name.characterLimit = WorkshopPreferences.NameLimit;
            name.textComponent.horizontalOverflow = HorizontalWrapMode.Wrap;
            name.textComponent.supportRichText = false;
            name.SetTextWithoutNotify(WorkshopPreferences.PlayerName);
            Click(profile, "确认", new Vector2(352, -55), new Vector2(96, 45), () =>
            {
                string next = WorkshopPreferences.CleanName(name.text);
                if (next.Length > 0)
                {
                    WorkshopPreferences.SetName(next);
                    room.PublishName();
                }
                name.SetTextWithoutNotify(WorkshopPreferences.PlayerName);
            });

            var controls = SettingsSection("操作", new Vector2(520, -96), new Vector2(528, 152));
            SettingChoices(controls, "奔跑方式", 52, "长按", "切换", "Tomorin.ToggleSprint", WorkshopPreferences.ToggleSprint);
            SettingChoices(controls, "蹲下方式", 99, "长按", "切换", "Tomorin.ToggleCrouch", WorkshopPreferences.ToggleCrouch);

            var display = SettingsSection("画面", new Vector2(520, -268), new Vector2(528, 220));
            SettingChoices(display, "垂直同步", 52, "关闭", "开启", WorkshopPreferences.VSyncKey,
                WorkshopPreferences.VSync, WorkshopPreferences.ApplyFramePacing);
            SettingChoices(display, "全屏", 99, "关闭", "开启", WorkshopPreferences.FullscreenKey,
                WorkshopPreferences.Fullscreen, WorkshopPreferences.ApplyFullscreen);
            FrameLimitButtons(display);

            foreach (var button in settings.GetComponentsInChildren<Button>())
                button.gameObject.AddComponent<WorkshopButtonMotion>();
        }

        private RectTransform SettingsSection(string title, Vector2 position, Vector2 size)
        {
            var section = Box(title, settings, TopLeft, position, size, Panel);
            TextAt(section, title, 22, Ice, new Vector2(20, -12), new Vector2(220, 34)).fontStyle = FontStyle.Bold;
            return section;
        }

        private void VolumeSlider(RectTransform section, string label, string key, int top, float value, Action<float> apply)
        {
            TextAt(section, label, 20, Ink, new Vector2(20, -top), new Vector2(160, 26));
            var number = TextAt(section, $"{value:P0}", 19, Ice, new Vector2(360, -top), new Vector2(88, 26));
            number.alignment = TextAnchor.MiddleRight;
            var bar = Box(label, section, TopLeft, new Vector2(20, -top - 27), new Vector2(428, 27), Color.clear);
            bar.GetComponent<Image>().raycastTarget = true;
            var track = Box("Track", bar, Middle, Vector2.zero, new Vector2(410, 6), Control);
            var fill = Full("Fill", track, Ice);
            var area = Box("Handle area", bar, Middle, Vector2.zero, new Vector2(410, 18), null);
            var handle = Box("Handle", area, Middle, Vector2.zero, new Vector2(14, 0), Ice);
            var slider = bar.gameObject.AddComponent<Slider>();
            slider.fillRect = fill;
            slider.handleRect = handle;
            slider.targetGraphic = handle.GetComponent<Image>();
            slider.navigation = new Navigation { mode = Navigation.Mode.None };
            slider.transition = Selectable.Transition.None;
            slider.SetValueWithoutNotify(value);
            slider.onValueChanged.AddListener(next =>
            {
                number.text = $"{next:P0}";
                PlayerPrefs.SetFloat(key, next);
                apply(next);
            });
        }

        private void SettingChoices(RectTransform section, string label, int top, string off, string on,
            string key, bool current, Action apply = null)
        {
            TextAt(section, label, 20, Ink, new Vector2(20, -top), new Vector2(200, 37));
            var size = new Vector2(100, 37);
            var labels = new Text[2];
            labels[0] = Click(section, off, new Vector2(300, -top), size, () => Set(false)).GetComponentInChildren<Text>();
            labels[1] = Click(section, on, new Vector2(408, -top), size, () => Set(true)).GetComponentInChildren<Text>();
            Refresh(current);

            void Set(bool enabled)
            {
                PlayerPrefs.SetInt(key, enabled ? 1 : 0);
                Refresh(enabled);
                apply?.Invoke();
            }

            void Refresh(bool enabled)
            {
                StyleSettingChoice(labels[0], !enabled);
                StyleSettingChoice(labels[1], enabled);
            }
        }

        private void FrameLimitButtons(RectTransform section)
        {
            TextAt(section, "帧率上限", 20, Ink, new Vector2(20, -152), new Vector2(106, 38));
            var choices = WorkshopPreferences.FrameLimits;
            var labels = new Text[choices.Length];
            for (int i = 0; i < choices.Length; i++)
            {
                int frameLimit = choices[i];
                var control = Click(section, frameLimit < 0 ? "无限制" : frameLimit.ToString(),
                    new Vector2(126 + 78 * i, -152), new Vector2(70, 38), () =>
                    {
                        PlayerPrefs.SetInt(WorkshopPreferences.FrameLimitKey, frameLimit);
                        WorkshopPreferences.ApplyFramePacing();
                        Refresh();
                    });
                labels[i] = control.GetComponentInChildren<Text>();
            }
            Refresh();

            void Refresh()
            {
                for (int i = 0; i < labels.Length; i++)
                    StyleSettingChoice(labels[i], choices[i] == WorkshopPreferences.FrameLimit);
            }
        }

        private static void StyleSettingChoice(Text label, bool current)
        {
            label.color = current ? Ice : Ink;
            label.fontStyle = current ? FontStyle.Bold : FontStyle.Normal;
        }

        private void StartAudio()
        {
            music = gameObject.AddComponent<AudioSource>();
            music.playOnAwake = false;
            music.volume = WorkshopPreferences.MusicVolume;
            BuildWorkshopAudio();
            music.clip = menuMusic;
            music.loop = true;
        }

        internal void PlayStoneSound(bool dropping) => QueueCue(dropping ? 6 : 5, 0);
    }
}
